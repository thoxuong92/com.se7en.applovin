using System;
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
        public BannerPosition BannerPosition = BannerPosition.BottomCenter;
        public BannerColor BannerColor = BannerColor.NoColor;

        /// <summary>
        /// Khoá trong Info*.json bật việc package SE7EN tự khởi tạo AppLovin MAX và báo doanh thu quảng cáo
        /// (giá trị "true"). Mặc định tắt: nhiều game đã có code quảng cáo riêng đọc cùng file Info*.json, nếu
        /// package cũng khởi tạo MAX thì mỗi lượt hiển thị bị báo doanh thu hai lần lên Firebase / Adjust.
        /// </summary>
        public const string ManageMaxKey = "SE7ENManageMax";

        /// <summary>true khi Info*.json có "SE7ENManageMax": "true".</summary>
        public bool ManageMax;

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

                    config.ManageMax = string.Equals(AppLovinInfoJson.Get(text, ManageMaxKey), "true", StringComparison.OrdinalIgnoreCase);

                    string posStr = AppLovinInfoJson.Get(text, "BannerPosition");
                    if (!string.IsNullOrEmpty(posStr) && Enum.TryParse<BannerPosition>(posStr, true, out var pos))
                    {
                        config.BannerPosition = pos;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogError($"[AppLovinConfig] Lỗi nạp cấu hình từ Resources: {ex.Message}");
            }
            return config;
        }
    }
}
