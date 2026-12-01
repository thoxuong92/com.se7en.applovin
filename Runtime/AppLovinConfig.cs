using System;
using System.Collections.Generic;
using UnityEngine;
using Unity.Core.Logging;

namespace Unity.AppLovin
{
    public enum BannerPosition
    {
        TopLeft = 0,
        TopCenter = 1,
        TopRight = 2,
        Centered = 3,
        BottomLeft = 4,
        BottomCenter = 5,
        BottomRight = 6
    }

    public enum BannerColor
    {
        NoColor = 0,
        Black = 1,
        White = 2
    }

    [Serializable]
    public class AppLovinConfig
    {
        public string SdkKey = "";
        public string AppOpenId = "";
        public string BannerId = "";
        public string InterstitialId = "";
        public string RewardedId = "";

        /// <summary>Ad unit MREC, khoá "MREC" trong Info*.json. Rỗng thì AdsService.ShowMrec không làm gì.</summary>
        public string MrecId = "";

        public BannerPosition BannerPosition = BannerPosition.BottomCenter;
        public BannerColor BannerColor = BannerColor.NoColor;

        /// <summary>
        /// Màu nền phía sau banner, khoá "BannerColor" trong Info*.json: "Black", "White" hoặc mã "#RRGGBB".
        /// null (mặc định): không đặt màu nền.
        /// </summary>
        public Color? BannerBackgroundColor;

        /// <summary>Banner tự co theo chiều rộng màn hình, khoá "BannerAdaptive". Mặc định bật, giống mặc định của MAX.</summary>
        public bool BannerAdaptive = true;

        /// <summary>
        /// Khoá trong Info*.json bật việc package SE7EN tự khởi tạo AppLovin MAX và báo doanh thu quảng cáo
        /// (giá trị "true"). Mặc định tắt: nhiều game đã có code quảng cáo riêng đọc cùng file Info*.json, nếu
        /// package cũng khởi tạo MAX thì mỗi lượt hiển thị bị báo doanh thu hai lần lên Firebase / Adjust.
        /// </summary>
        public const string ManageMaxKey = "SE7ENManageMax";

        /// <summary>
        /// Khoá trong Info*.json ("true") để package KHÔNG tự gọi MaxSdk.InitializeSdk lúc mở game mà chờ game gọi
        /// <see cref="AppLovinAdsAdapter.StartSdk"/>. Dùng khi game phải hỏi consent / tuổi người chơi trước
        /// (đặt qua <see cref="AppLovinPrivacy"/>) rồi mới được khởi tạo MAX.
        /// </summary>
        public const string ManualInitKey = "SE7ENMaxManualInit";

        public const string TestDeviceIdsKey = "MaxTestDeviceIds";
        public const string VerboseLoggingKey = "MaxVerboseLogging";
        public const string MediationDebuggerKey = "MaxMediationDebugger";

        /// <summary>true khi Info*.json có "SE7ENManageMax": "true".</summary>
        public bool ManageMax;

        /// <summary>true khi Info*.json có "SE7ENMaxManualInit": "true".</summary>
        public bool ManualInit;

        /// <summary>
        /// Advertising ID (GAID / IDFA) của các máy test, khoá "MaxTestDeviceIds": mảng JSON hoặc chuỗi ngăn cách bằng
        /// dấu phẩy. Các máy này luôn nhận quảng cáo test của AppLovin.
        /// </summary>
        public List<string> TestDeviceIds = new List<string>();

        /// <summary>Bật log chi tiết của MAX SDK, khoá "MaxVerboseLogging": "true".</summary>
        public bool VerboseLogging;

        /// <summary>
        /// Tự mở Mediation Debugger sau khi MAX khởi tạo xong, khoá "MaxMediationDebugger": "true". Chỉ có tác dụng
        /// trong development build, để lỡ quên tắt thì bản release không bật debugger lên trước mặt người chơi.
        /// </summary>
        public bool ShowMediationDebugger;

        public static AppLovinConfig LoadFromResources()
        {
            var config = new AppLovinConfig();
            try
            {
                string platformSuffix = Application.platform == RuntimePlatform.Android ? "_Android" : (Application.platform == RuntimePlatform.IPhonePlayer ? "_iOS" : "");
                TextAsset data = Resources.Load<TextAsset>($"Info{platformSuffix}") ?? Resources.Load<TextAsset>("Info");

                if (data != null && !string.IsNullOrEmpty(data.text))
                {
                    // Chỉ đọc khoá cấp ngoài cùng, đúng hoa thường: không lấy nhầm dữ liệu riêng của game lồng bên trong
                    // (vd. "data": { "max": { "sdkKey": ... } }).
                    string text = data.text;
                    config.SdkKey = AppLovinInfoJson.Get(text, "SDKMax", "SdkKey");
                    config.AppOpenId = AppLovinInfoJson.Get(text, "AppOpen", "AppOpenId");
                    config.BannerId = AppLovinInfoJson.Get(text, "Banner", "BannerId");
                    config.InterstitialId = AppLovinInfoJson.Get(text, "Interstitial", "InterstitialId");
                    config.RewardedId = AppLovinInfoJson.Get(text, "Rewarded", "RewardedId");
                    config.MrecId = AppLovinInfoJson.Get(text, "MREC", "Mrec", "MRec", "MrecId");

                    config.ManageMax = IsTrue(AppLovinInfoJson.Get(text, ManageMaxKey));
                    config.ManualInit = IsTrue(AppLovinInfoJson.Get(text, ManualInitKey));
                    config.VerboseLogging = IsTrue(AppLovinInfoJson.Get(text, VerboseLoggingKey));
                    config.ShowMediationDebugger = IsTrue(AppLovinInfoJson.Get(text, MediationDebuggerKey));
                    config.TestDeviceIds = Unity.Core.Helpers.FlatJson.GetList(text, TestDeviceIdsKey);

                    string posStr = AppLovinInfoJson.Get(text, "BannerPosition");
                    if (!string.IsNullOrEmpty(posStr) && Enum.TryParse<BannerPosition>(posStr, true, out var pos))
                    {
                        config.BannerPosition = pos;
                    }

                    string adaptive = AppLovinInfoJson.Get(text, "BannerAdaptive");
                    if (!string.IsNullOrEmpty(adaptive)) config.BannerAdaptive = IsTrue(adaptive);

                    ApplyBannerColor(config, AppLovinInfoJson.Get(text, "BannerColor"));
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogError($"[AppLovinConfig] Lỗi nạp cấu hình từ Resources: {ex.Message}");
            }
            return config;
        }

        private static bool IsTrue(string value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

        // "Black" / "White" / "NoColor" hoặc mã "#RRGGBB".
        private static void ApplyBannerColor(AppLovinConfig config, string value)
        {
            if (string.IsNullOrEmpty(value)) return;

            if (Enum.TryParse<BannerColor>(value, true, out var named))
            {
                config.BannerColor = named;
                if (named == BannerColor.Black) config.BannerBackgroundColor = Color.black;
                else if (named == BannerColor.White) config.BannerBackgroundColor = Color.white;
                return;
            }

            if (ColorUtility.TryParseHtmlString(value, out var parsed)) config.BannerBackgroundColor = parsed;
            else AppLogger.LogWarning($"[AppLovinConfig] BannerColor '{value}' không hợp lệ (dùng Black, White hoặc #RRGGBB).");
        }
    }
}
