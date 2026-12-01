using UnityEngine;
using Unity.Core.Logging;

namespace Unity.AppLovin
{
    /// <summary>
    /// Cài đặt quyền riêng tư cho AppLovin MAX: consent (GDPR), "do not sell" (CCPA) và người dùng dưới tuổi.
    ///
    /// MAX phải nhận các giá trị này TRƯỚC khi khởi tạo. Package tự khởi tạo MAX ngay lúc mở game, nên game có màn
    /// hỏi consent / tuổi thì bật "SE7ENMaxManualInit": "true" trong Info*.json, hỏi người chơi, gọi các hàm ở đây
    /// rồi mới gọi <see cref="AppLovinAdsAdapter.StartSdk"/>. Đặt sau khi MAX đã chạy vẫn được: giá trị áp dụng cho
    /// các lượt tải quảng cáo kế tiếp.
    ///
    /// Consent và "do not sell" được MAX SDK tự lưu trên thiết bị, nên phiên sau không cần đặt lại. Game dùng luồng
    /// hỏi consent có sẵn của MAX (Terms and Privacy Policy Flow trong AppLovin Integration Manager) thì không cần
    /// gọi <see cref="SetHasUserConsent"/>.
    /// </summary>
    public static class AppLovinPrivacy
    {
        private const string PrefAgeRestricted = "se7en.applovin.age_restricted";

        private static bool _ageRestrictedLoaded;
        private static bool _isAgeRestrictedUser;

        /// <summary>Consent game đã đặt trong phiên này; null nếu chưa đặt (MAX dùng giá trị nó đã lưu, nếu có).</summary>
        public static bool? HasUserConsent { get; private set; }

        /// <summary>"Do not sell" game đã đặt trong phiên này; null nếu chưa đặt.</summary>
        public static bool? DoNotSell { get; private set; }

        /// <summary>
        /// Người chơi chưa đủ tuổi theo luật nơi họ ở (COPPA, chương trình Families của Google Play...).
        /// Được lưu qua PlayerPrefs để phiên sau áp dụng ngay từ lúc mở game.
        /// </summary>
        public static bool IsAgeRestrictedUser
        {
            get
            {
                if (!_ageRestrictedLoaded)
                {
                    _isAgeRestrictedUser = PlayerPrefs.GetInt(PrefAgeRestricted, 0) == 1;
                    _ageRestrictedLoaded = true;
                }
                return _isAgeRestrictedUser;
            }
        }

        /// <summary>Người chơi đồng ý (true) hay từ chối (false) quảng cáo cá nhân hoá theo GDPR.</summary>
        public static void SetHasUserConsent(bool hasUserConsent)
        {
            HasUserConsent = hasUserConsent;
            AppLovinAdsAdapter.Current?.ApplyPrivacy();
        }

        /// <summary>Người chơi yêu cầu không bán dữ liệu của họ (CCPA và các luật tương tự ở Mỹ).</summary>
        public static void SetDoNotSell(bool doNotSell)
        {
            DoNotSell = doNotSell;
            AppLovinAdsAdapter.Current?.ApplyPrivacy();
        }

        /// <summary>
        /// Đánh dấu người chơi dưới tuổi. AppLovin MAX không phục vụ trẻ em (từ MAX SDK 13 đã bỏ hẳn
        /// SetIsAgeRestrictedUser, điều khoản của AppLovin cấm khởi tạo SDK cho người dùng dưới tuổi), nên khi đặt
        /// true package KHÔNG khởi tạo MAX; nếu MAX đã chạy thì ẩn banner / MREC và ngừng hiển thị mọi quảng cáo.
        /// </summary>
        public static void SetAgeRestrictedUser(bool isAgeRestricted)
        {
            _isAgeRestrictedUser = isAgeRestricted;
            _ageRestrictedLoaded = true;
            PlayerPrefs.SetInt(PrefAgeRestricted, isAgeRestricted ? 1 : 0);
            PlayerPrefs.Save();

            if (isAgeRestricted)
            {
                AppLogger.LogWarning("[AppLovinPrivacy] Người chơi dưới tuổi: package không khởi tạo AppLovin MAX và không hiển thị quảng cáo.");
            }
            AppLovinAdsAdapter.Current?.ApplyPrivacy();
        }
    }
}
