using System;
using System.Threading.Tasks;
using UnityEngine;
using Unity.Core.Logging;
using Unity.Core.Services.Ads;
using Unity.Core.Services.Tracking;

namespace Unity.AppLovin
{
    /// <summary>
    /// Adapter tích hợp AppLovin MAX Mediation với hệ thống AdsService & TrackingService của Unity Core Framework.
    /// Quản lý toàn bộ vòng đời SDK, tự động tải quảng cáo với Exponential Backoff,
    /// gửi Impression-level Revenue (ILRD) sang TrackingService/AnalyticsService,
    /// và cung cấp cơ chế Mock an toàn khi chưa cài package AppLovin MAX hoặc chưa bật "SE7ENManageMax".
    ///
    /// Phần gọi MAX SDK được biên dịch khi có define APPLOVIN_MAX_ENABLED (Unity.AppLovin.asmdef tự bật khi project có
    /// package com.applovin.mediation.ads). Gọi thẳng API của MAX chứ không qua reflection: MAX đổi API thì project
    /// báo lỗi biên dịch, thay vì quảng cáo lặng lẽ không chạy.
    /// </summary>
    public class AppLovinAdsAdapter : IAdsService
    {
        public AppLovinConfig Config { get; private set; }

        private bool _isInitialized;
        public bool IsInitialized => _isInitialized;

        public bool CanShowBanner => _isInitialized && !string.IsNullOrEmpty(Config?.BannerId);

        private bool _isInterstitialReady;
        public bool CanShowInterstitial => _isInitialized && (_hasMaxSdk ? CheckInterstitialReady() : _isInterstitialReady);

        private bool _isRewardedReady;
        public bool CanShowRewarded => _isInitialized && (_hasMaxSdk ? CheckRewardedReady() : _isRewardedReady);

        private bool _isAppOpenReady;
        public bool CanShowAppOpen => _isInitialized && (_hasMaxSdk ? CheckAppOpenReady() : _isAppOpenReady);

        private Action _interstitialCallback;
        private Action<bool> _rewardedCallback;
        private Action _appOpenCallback;

        // true khi adapter đang điều khiển MAX SDK thật; false thì mọi lệnh Show/Load chạy kiểu Mock.
        private bool _hasMaxSdk;

        // AdsService.Register gọi Initialize() rồi ServiceRegistry.Register gọi thêm lần nữa: chỉ chạy một lần,
        // nếu không mọi callback của MAX bị gắn hai lần (doanh thu báo gấp đôi).
        private bool _initializeCalled;

#if APPLOVIN_MAX_ENABLED
        private bool _callbacksBound;
        private int _retryCountInterstitial;
        private int _retryCountRewarded;
        private int _retryCountAppOpen;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AutoRegister()
        {
            AdsService.Register(new AppLovinAdsAdapter());
        }

        public void Initialize()
        {
            if (_initializeCalled) return;
            _initializeCalled = true;

            AppLogger.Log("[AppLovinAdsAdapter] Khởi tạo AppLovin MAX Service...");
            Config = AppLovinConfig.LoadFromResources();

            // Chỉ khởi tạo MAX và nhận callback doanh thu khi Info*.json bật "SE7ENManageMax": "true".
            // Callback của MAX là sự kiện tĩnh dùng chung: đã gắn vào là nhận doanh thu của MỌI quảng cáo, kể cả quảng
            // cáo do code riêng của game hiển thị — game tự quản lý MAX mà package cũng gắn thì doanh thu bị báo 2 lần.
            if (!Config.ManageMax)
            {
                if (!string.IsNullOrEmpty(Config.SdkKey))
                {
                    AppLogger.LogWarning("[AppLovinAdsAdapter] Info*.json có SDK Key nhưng chưa bật \"" + AppLovinConfig.ManageMaxKey +
                        "\": \"true\" → package KHÔNG khởi tạo MAX, không báo doanh thu (để code quảng cáo riêng của game làm). " +
                        "Muốn package quản lý MAX: bật ô tương ứng trong Unity Core > AppLovin MAX > Integration & Mediation Setup.");
                }
                StartMock();
                return;
            }

            if (string.IsNullOrEmpty(Config.SdkKey))
            {
                AppLogger.LogWarning("[AppLovinAdsAdapter] Không tìm thấy SDK Key trong cấu hình Info.json. Chạy ở chế độ Mock.");
                StartMock();
                return;
            }

#if APPLOVIN_MAX_ENABLED
            InitRealSdk();
#else
            AppLogger.LogWarning("[AppLovinAdsAdapter] Project chưa có AppLovin MAX SDK (package com.applovin.mediation.ads). Chạy ở chế độ Mock. " +
                "Cài SDK ở Unity Core > Package Manager Hub > tab Plugins; nếu MAX được cài bằng .unitypackage thì thêm " +
                "APPLOVIN_MAX_ENABLED vào Scripting Define Symbols.");
            StartMock();
#endif
        }

        public void Shutdown()
        {
            AppLogger.Log("[AppLovinAdsAdapter] Dừng AppLovin MAX Service.");
#if APPLOVIN_MAX_ENABLED
            UnbindCallbacks();
#endif
            _isInitialized = false;
            _hasMaxSdk = false;
            _initializeCalled = false;
        }

        // Mọi lệnh Show/Load chạy kiểu Mock, không đụng tới MaxSdk.
        private void StartMock()
        {
            _hasMaxSdk = false;
            _isInitialized = true;
            _isInterstitialReady = true;
            _isRewardedReady = true;
            _isAppOpenReady = true;
        }

#if APPLOVIN_MAX_ENABLED
        #region Real SDK Integration
        private void InitRealSdk()
        {
            try
            {
                AppLogger.Log($"[AppLovinAdsAdapter] Gắn kết AppLovin MAX SDK Key: {MaskKey(Config.SdkKey)}");

                _hasMaxSdk = true;
                BindCallbacks();
                ApplySdkKey(Config.SdkKey);
                MaxSdk.InitializeSdk();
            }
            catch (Exception ex)
            {
                AppLogger.LogError($"[AppLovinAdsAdapter] Lỗi khởi tạo MaxSdk: {ex.Message}. Chuyển sang chế độ Mock.");
                UnbindCallbacks();
                StartMock();
            }
        }

        // MaxSdk.SetSdkKey đã bị AppLovin đánh dấu lỗi thời (SDK Key nay đặt trong AppLovin Integration Manager, cửa sổ
        // Setup của package ghi giúp). Vẫn gọi để các project chỉ có key trong Info*.json chạy được. Gọi thẳng chứ không
        // qua reflection: hàm chỉ được gọi bằng reflection thì bị managed stripping bỏ mất khi build.
        private static void ApplySdkKey(string sdkKey)
        {
#pragma warning disable 0618
            MaxSdk.SetSdkKey(sdkKey);
#pragma warning restore 0618
        }

        private static string MaskKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            return key.Length <= 8 ? "***" : key.Substring(0, 4) + "***" + key.Substring(key.Length - 4);
        }

        private void BindCallbacks()
        {
            if (_callbacksBound) return;
            _callbacksBound = true;

            MaxSdkCallbacks.OnSdkInitializedEvent += OnSdkInitialized;

            MaxSdkCallbacks.Interstitial.OnAdLoadedEvent += OnInterstitialLoaded;
            MaxSdkCallbacks.Interstitial.OnAdLoadFailedEvent += OnInterstitialLoadFailed;
            MaxSdkCallbacks.Interstitial.OnAdDisplayFailedEvent += OnInterstitialDisplayFailed;
            MaxSdkCallbacks.Interstitial.OnAdHiddenEvent += OnInterstitialHidden;
            MaxSdkCallbacks.Interstitial.OnAdRevenuePaidEvent += OnAdRevenuePaid;

            MaxSdkCallbacks.Rewarded.OnAdLoadedEvent += OnRewardedLoaded;
            MaxSdkCallbacks.Rewarded.OnAdLoadFailedEvent += OnRewardedLoadFailed;
            MaxSdkCallbacks.Rewarded.OnAdDisplayFailedEvent += OnRewardedDisplayFailed;
            MaxSdkCallbacks.Rewarded.OnAdHiddenEvent += OnRewardedHidden;
            MaxSdkCallbacks.Rewarded.OnAdReceivedRewardEvent += OnRewardedReceivedReward;
            MaxSdkCallbacks.Rewarded.OnAdRevenuePaidEvent += OnAdRevenuePaid;

            MaxSdkCallbacks.Banner.OnAdRevenuePaidEvent += OnAdRevenuePaid;

            MaxSdkCallbacks.AppOpen.OnAdLoadedEvent += OnAppOpenLoaded;
            MaxSdkCallbacks.AppOpen.OnAdLoadFailedEvent += OnAppOpenLoadFailed;
            MaxSdkCallbacks.AppOpen.OnAdDisplayFailedEvent += OnAppOpenDisplayFailed;
            MaxSdkCallbacks.AppOpen.OnAdHiddenEvent += OnAppOpenHidden;
            MaxSdkCallbacks.AppOpen.OnAdRevenuePaidEvent += OnAdRevenuePaid;
        }

        private void UnbindCallbacks()
        {
            if (!_callbacksBound) return;
            _callbacksBound = false;

            MaxSdkCallbacks.OnSdkInitializedEvent -= OnSdkInitialized;

            MaxSdkCallbacks.Interstitial.OnAdLoadedEvent -= OnInterstitialLoaded;
            MaxSdkCallbacks.Interstitial.OnAdLoadFailedEvent -= OnInterstitialLoadFailed;
            MaxSdkCallbacks.Interstitial.OnAdDisplayFailedEvent -= OnInterstitialDisplayFailed;
            MaxSdkCallbacks.Interstitial.OnAdHiddenEvent -= OnInterstitialHidden;
            MaxSdkCallbacks.Interstitial.OnAdRevenuePaidEvent -= OnAdRevenuePaid;

            MaxSdkCallbacks.Rewarded.OnAdLoadedEvent -= OnRewardedLoaded;
            MaxSdkCallbacks.Rewarded.OnAdLoadFailedEvent -= OnRewardedLoadFailed;
            MaxSdkCallbacks.Rewarded.OnAdDisplayFailedEvent -= OnRewardedDisplayFailed;
            MaxSdkCallbacks.Rewarded.OnAdHiddenEvent -= OnRewardedHidden;
            MaxSdkCallbacks.Rewarded.OnAdReceivedRewardEvent -= OnRewardedReceivedReward;
            MaxSdkCallbacks.Rewarded.OnAdRevenuePaidEvent -= OnAdRevenuePaid;

            MaxSdkCallbacks.Banner.OnAdRevenuePaidEvent -= OnAdRevenuePaid;

            MaxSdkCallbacks.AppOpen.OnAdLoadedEvent -= OnAppOpenLoaded;
            MaxSdkCallbacks.AppOpen.OnAdLoadFailedEvent -= OnAppOpenLoadFailed;
            MaxSdkCallbacks.AppOpen.OnAdDisplayFailedEvent -= OnAppOpenDisplayFailed;
            MaxSdkCallbacks.AppOpen.OnAdHiddenEvent -= OnAppOpenHidden;
            MaxSdkCallbacks.AppOpen.OnAdRevenuePaidEvent -= OnAdRevenuePaid;
        }

        private void OnSdkInitialized(MaxSdkBase.SdkConfiguration sdkConfiguration)
        {
            _isInitialized = true;
            AppLogger.Log("[AppLovinAdsAdapter] AppLovin MAX SDK đã khởi tạo thành công!");

            RequestInterstitial();
            RequestRewarded();
            RequestAppOpen();
            RequestBanner();
        }
        #endregion

        #region Callback Handlers
        // Sau khi chờ để tải lại: bỏ qua nếu adapter đã dừng hoặc đã thoát Play Mode trong lúc chờ.
        private bool CanRetryLoad => _hasMaxSdk && Application.isPlaying;

        private static float RetryDelaySeconds(int retryCount) => Mathf.Pow(2, Mathf.Min(5, retryCount));

        private void OnInterstitialLoaded(string adUnitId, MaxSdkBase.AdInfo adInfo)
        {
            _retryCountInterstitial = 0;
            AppLogger.Log($"[AppLovinAdsAdapter] Interstitial đã tải thành công: {adUnitId}");
        }

        private async void OnInterstitialLoadFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo)
        {
            _retryCountInterstitial++;
            float retryDelay = RetryDelaySeconds(_retryCountInterstitial);
            AppLogger.LogWarning($"[AppLovinAdsAdapter] Tải Interstitial thất bại ({errorInfo?.Message}). Thử lại sau {retryDelay}s (Lần {_retryCountInterstitial})...");
            await Task.Delay(TimeSpan.FromSeconds(retryDelay));
            if (CanRetryLoad) RequestInterstitial();
        }

        private void OnInterstitialDisplayFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo, MaxSdkBase.AdInfo adInfo)
        {
            AppLogger.LogWarning($"[AppLovinAdsAdapter] Hiển thị Interstitial thất bại ({errorInfo?.Message}).");
            CompleteInterstitial();
        }

        private void OnInterstitialHidden(string adUnitId, MaxSdkBase.AdInfo adInfo)
        {
            CompleteInterstitial();
        }

        private void CompleteInterstitial()
        {
            var cb = _interstitialCallback;
            _interstitialCallback = null;
            cb?.Invoke();

            RequestInterstitial();
        }

        private void OnRewardedLoaded(string adUnitId, MaxSdkBase.AdInfo adInfo)
        {
            _retryCountRewarded = 0;
            AppLogger.Log($"[AppLovinAdsAdapter] Rewarded Video đã tải thành công: {adUnitId}");
        }

        private async void OnRewardedLoadFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo)
        {
            _retryCountRewarded++;
            float retryDelay = RetryDelaySeconds(_retryCountRewarded);
            AppLogger.LogWarning($"[AppLovinAdsAdapter] Tải Rewarded thất bại ({errorInfo?.Message}). Thử lại sau {retryDelay}s (Lần {_retryCountRewarded})...");
            await Task.Delay(TimeSpan.FromSeconds(retryDelay));
            if (CanRetryLoad) RequestRewarded();
        }

        private void OnRewardedDisplayFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo, MaxSdkBase.AdInfo adInfo)
        {
            AppLogger.LogWarning($"[AppLovinAdsAdapter] Hiển thị Rewarded thất bại ({errorInfo?.Message}).");
            CompleteRewarded(false);
            RequestRewarded();
        }

        private void OnRewardedHidden(string adUnitId, MaxSdkBase.AdInfo adInfo)
        {
            // Đã nhận thưởng thì callback được gọi ở OnRewardedReceivedReward rồi; còn callback nghĩa là đóng ngang.
            CompleteRewarded(false);
            RequestRewarded();
        }

        private void OnRewardedReceivedReward(string adUnitId, MaxSdkBase.Reward reward, MaxSdkBase.AdInfo adInfo)
        {
            AppLogger.Log($"[AppLovinAdsAdapter] Người chơi đã nhận phần thưởng từ Rewarded Ad: {adUnitId}");
            CompleteRewarded(true);
        }

        private void CompleteRewarded(bool earned)
        {
            var cb = _rewardedCallback;
            _rewardedCallback = null;
            cb?.Invoke(earned);
        }

        private void OnAppOpenLoaded(string adUnitId, MaxSdkBase.AdInfo adInfo)
        {
            _retryCountAppOpen = 0;
            AppLogger.Log($"[AppLovinAdsAdapter] App Open Ad đã sẵn sàng: {adUnitId}");
        }

        private async void OnAppOpenLoadFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo)
        {
            _retryCountAppOpen++;
            float retryDelay = RetryDelaySeconds(_retryCountAppOpen);
            AppLogger.LogWarning($"[AppLovinAdsAdapter] Tải App Open thất bại ({errorInfo?.Message}). Thử lại sau {retryDelay}s (Lần {_retryCountAppOpen})...");
            await Task.Delay(TimeSpan.FromSeconds(retryDelay));
            if (CanRetryLoad) RequestAppOpen();
        }

        private void OnAppOpenDisplayFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo, MaxSdkBase.AdInfo adInfo)
        {
            AppLogger.LogWarning($"[AppLovinAdsAdapter] Hiển thị App Open thất bại ({errorInfo?.Message}).");
            CompleteAppOpen();
        }

        private void OnAppOpenHidden(string adUnitId, MaxSdkBase.AdInfo adInfo)
        {
            CompleteAppOpen();
        }

        private void CompleteAppOpen()
        {
            var cb = _appOpenCallback;
            _appOpenCallback = null;
            cb?.Invoke();

            RequestAppOpen();
        }

        private void OnAdRevenuePaid(string adUnitId, MaxSdkBase.AdInfo adInfo)
        {
            if (adInfo == null) return;

            try
            {
                string networkName = string.IsNullOrEmpty(adInfo.NetworkName) ? "AppLovin" : adInfo.NetworkName;
                string format = string.IsNullOrEmpty(adInfo.AdFormat) ? "UNKNOWN" : adInfo.AdFormat;
                string country = MaxSdk.GetSdkConfiguration()?.CountryCode;

                var revInfo = new AdRevenueInfo
                {
                    Source = "AppLovin",
                    NetworkName = networkName,
                    AdUnitId = adUnitId,
                    Revenue = adInfo.Revenue,
                    Currency = "USD",
                    Format = format,
                    Placement = adInfo.Placement ?? "",
                    CountryCode = string.IsNullOrEmpty(country) ? "US" : country
                };

                // Chỉ báo qua TrackingService: các provider ở đó tự gửi đúng dạng của từng SDK (Firebase gửi event
                // "ad_impression", Adjust / AppsFlyer gửi ad revenue). Gửi thêm "ad_impression" qua AnalyticsService
                // thì Firebase nhận hai event cho một lượt hiển thị, còn Adjust nhận một event có token không tồn tại.
                TrackingService.TrackRevenue(revInfo);
            }
            catch (Exception ex)
            {
                AppLogger.LogError($"[AppLovinAdsAdapter] Lỗi phân tích AdRevenue: {ex.Message}");
            }
        }
        #endregion

        #region MAX SDK Calls
        private void MaxShowBanner() => MaxSdk.ShowBanner(Config.BannerId);
        private void MaxHideBanner() => MaxSdk.HideBanner(Config.BannerId);
        private void MaxShowInterstitial(string placement) => MaxSdk.ShowInterstitial(Config.InterstitialId, placement);
        private void MaxShowRewarded(string placement) => MaxSdk.ShowRewardedAd(Config.RewardedId, placement);
        private void MaxShowAppOpen(string placement) => MaxSdk.ShowAppOpenAd(Config.AppOpenId, placement);
        private void MaxLoadInterstitial() => MaxSdk.LoadInterstitial(Config.InterstitialId);
        private void MaxLoadRewarded() => MaxSdk.LoadRewardedAd(Config.RewardedId);
        private void MaxLoadAppOpen() => MaxSdk.LoadAppOpenAd(Config.AppOpenId);
        private bool MaxInterstitialReady() => MaxSdk.IsInterstitialReady(Config.InterstitialId);
        private bool MaxRewardedReady() => MaxSdk.IsRewardedAdReady(Config.RewardedId);
        private bool MaxAppOpenReady() => MaxSdk.IsAppOpenAdReady(Config.AppOpenId);

        // Banner được tạo ẩn; ShowBanner mới hiện.
        private void MaxCreateBanner() => MaxSdk.CreateBanner(Config.BannerId, new MaxSdkBase.AdViewConfiguration(ToMaxPosition(Config.BannerPosition)));

        // Đổi theo tên: hai enum không cùng thứ tự (MAX có thêm CenterLeft / CenterRight ở giữa).
        private static MaxSdkBase.AdViewPosition ToMaxPosition(BannerPosition position)
        {
            switch (position)
            {
                case BannerPosition.TopLeft: return MaxSdkBase.AdViewPosition.TopLeft;
                case BannerPosition.TopCenter: return MaxSdkBase.AdViewPosition.TopCenter;
                case BannerPosition.TopRight: return MaxSdkBase.AdViewPosition.TopRight;
                case BannerPosition.Centered: return MaxSdkBase.AdViewPosition.Centered;
                case BannerPosition.BottomLeft: return MaxSdkBase.AdViewPosition.BottomLeft;
                case BannerPosition.BottomRight: return MaxSdkBase.AdViewPosition.BottomRight;
                default: return MaxSdkBase.AdViewPosition.BottomCenter;
            }
        }
        #endregion
#else
        // Không có MAX SDK: _hasMaxSdk luôn false nên các hàm dưới đây không bao giờ được gọi.
        private void MaxShowBanner() { }
        private void MaxHideBanner() { }
        private void MaxShowInterstitial(string placement) { }
        private void MaxShowRewarded(string placement) { }
        private void MaxShowAppOpen(string placement) { }
        private void MaxLoadInterstitial() { }
        private void MaxLoadRewarded() { }
        private void MaxLoadAppOpen() { }
        private bool MaxInterstitialReady() => false;
        private bool MaxRewardedReady() => false;
        private bool MaxAppOpenReady() => false;
        private void MaxCreateBanner() { }
#endif

        #region Ads Control Interface
        public void ShowBanner(string placement = "")
        {
            if (string.IsNullOrEmpty(Config?.BannerId)) return;

            if (_hasMaxSdk) MaxShowBanner();
            AppLogger.Log($"[AppLovinAdsAdapter] Show Banner | Placement: {placement}");
        }

        public void HideBanner()
        {
            if (string.IsNullOrEmpty(Config?.BannerId)) return;

            if (_hasMaxSdk) MaxHideBanner();
            AppLogger.Log("[AppLovinAdsAdapter] Hide Banner");
        }

        public void ShowInterstitial(string placement, Action onClosed = null)
        {
            _interstitialCallback = onClosed;
            AppLogger.Log($"[AppLovinAdsAdapter] Show Interstitial | Placement: {placement}");

            if (_hasMaxSdk && CheckInterstitialReady())
            {
                MaxShowInterstitial(placement);
            }
            else
            {
                // Mock, hoặc quảng cáo thật chưa sẵn sàng: trả điều khiển về game ngay.
                _isInterstitialReady = false;
                var cb = _interstitialCallback;
                _interstitialCallback = null;
                cb?.Invoke();
                RequestInterstitial();
            }
        }

        public void ShowRewarded(string placement, Action<bool> onReward = null)
        {
            _rewardedCallback = onReward;
            AppLogger.Log($"[AppLovinAdsAdapter] Show Rewarded | Placement: {placement}");

            if (_hasMaxSdk)
            {
                if (CheckRewardedReady())
                {
                    MaxShowRewarded(placement);
                }
                else
                {
                    // Có MAX thật mà quảng cáo chưa tải xong: không được trả thưởng.
                    CompleteRewardedWithoutAd(false);
                }
            }
            else
            {
                // Mock: trả thưởng ngay.
                CompleteRewardedWithoutAd(true);
            }
        }

        private void CompleteRewardedWithoutAd(bool earned)
        {
            _isRewardedReady = false;
            var cb = _rewardedCallback;
            _rewardedCallback = null;
            cb?.Invoke(earned);
            RequestRewarded();
        }

        public void ShowAppOpen(string placement, Action onClosed = null)
        {
            _appOpenCallback = onClosed;
            AppLogger.Log($"[AppLovinAdsAdapter] Show App Open | Placement: {placement}");

            if (_hasMaxSdk && CheckAppOpenReady())
            {
                MaxShowAppOpen(placement);
            }
            else
            {
                // Mock, hoặc quảng cáo thật chưa sẵn sàng: trả điều khiển về game ngay.
                _isAppOpenReady = false;
                var cb = _appOpenCallback;
                _appOpenCallback = null;
                cb?.Invoke();
                RequestAppOpen();
            }
        }

        private void RequestInterstitial()
        {
            if (string.IsNullOrEmpty(Config?.InterstitialId)) return;
            if (_hasMaxSdk) MaxLoadInterstitial();
            else _isInterstitialReady = true;
        }

        private void RequestRewarded()
        {
            if (string.IsNullOrEmpty(Config?.RewardedId)) return;
            if (_hasMaxSdk) MaxLoadRewarded();
            else _isRewardedReady = true;
        }

        private void RequestAppOpen()
        {
            if (string.IsNullOrEmpty(Config?.AppOpenId)) return;
            if (_hasMaxSdk) MaxLoadAppOpen();
            else _isAppOpenReady = true;
        }

        private void RequestBanner()
        {
            if (string.IsNullOrEmpty(Config?.BannerId)) return;
            if (_hasMaxSdk) MaxCreateBanner();
        }

        private bool CheckInterstitialReady()
        {
            return _hasMaxSdk && !string.IsNullOrEmpty(Config?.InterstitialId) && MaxInterstitialReady();
        }

        private bool CheckRewardedReady()
        {
            return _hasMaxSdk && !string.IsNullOrEmpty(Config?.RewardedId) && MaxRewardedReady();
        }

        private bool CheckAppOpenReady()
        {
            return _hasMaxSdk && !string.IsNullOrEmpty(Config?.AppOpenId) && MaxAppOpenReady();
        }
        #endregion
    }
}
