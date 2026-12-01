using System;
using System.Threading;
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
    /// gửi Impression-level Revenue (ILRD) sang TrackingService,
    /// và cung cấp cơ chế Mock an toàn khi chưa cài package AppLovin MAX hoặc chưa bật "SE7ENManageMax".
    ///
    /// Phần gọi MAX SDK được biên dịch khi có define APPLOVIN_MAX_ENABLED (Unity.AppLovin.asmdef tự bật khi project có
    /// package com.applovin.mediation.ads). Gọi thẳng API của MAX chứ không qua reflection: MAX đổi API thì project
    /// báo lỗi biên dịch, thay vì quảng cáo lặng lẽ không chạy.
    /// </summary>
    public class AppLovinAdsAdapter : IAdsServiceExtended
    {
        private enum Mode
        {
            /// <summary>Chưa khởi tạo, hoặc đang chờ game gọi <see cref="StartSdk"/>.</summary>
            None,

            /// <summary>Giả lập: không đụng tới MaxSdk.</summary>
            Mock,

            /// <summary>Đang điều khiển MAX SDK thật.</summary>
            Real,

            /// <summary>Không hiển thị quảng cáo (người chơi dưới tuổi).</summary>
            Disabled
        }

        // Trạng thái của một loại quảng cáo toàn màn hình.
        private sealed class Slot
        {
            public readonly AdType Type;
            public string AdUnitId = "";
            public AdShowListener Listener;
            public bool Displayed;
            public bool Earned;
            public bool Hidden;
            public bool Loading;
            public bool RetryPending;
            public int RetryCount;

            public Slot(AdType type)
            {
                Type = type;
            }
        }

        // Có mạng báo "nhận thưởng" trễ hơn "quảng cáo đóng" một chút: chờ thêm ngần này rồi mới kết luận không có thưởng.
        private const float RewardGraceSeconds = 0.5f;

        private const string DiagnosticsSectionName = "AppLovin MAX";

        /// <summary>
        /// Tham số lúc mở app (vd. <c>adb shell am start ... -e se7en_max_debugger 1</c>) để tự mở Mediation Debugger
        /// sau khi MAX khởi tạo xong, trên mọi bản build. Xem <see cref="DiagnosticsMode.GetLaunchArg"/>.
        /// </summary>
        public const string MediationDebuggerLaunchArg = "se7en_max_debugger";

        /// <summary>Adapter đang chạy; null khi chưa đăng ký hoặc đã Shutdown.</summary>
        public static AppLovinAdsAdapter Current { get; private set; }

        public AppLovinConfig Config { get; private set; }

        // Chỉ được phát khi có MAX SDK (banner / MREC được bấm).
#pragma warning disable 0067
        public event Action<AdType, string> AdViewClicked;
#pragma warning restore 0067

        private readonly Slot _interstitial = new Slot(AdType.Interstitial);
        private readonly Slot _rewarded = new Slot(AdType.Rewarded);
        private readonly Slot _appOpen = new Slot(AdType.AppOpen);

        private Mode _mode = Mode.None;
        private bool _isInitialized;
        private bool _waitingForStart;
        private CancellationTokenSource _cts;

        private bool _bannerShowing;
        private bool _mrecShowing;
        private string _bannerPlacement = "";
        private string _mrecPlacement = "";
        private Color? _bannerColor;
        private bool _collapsibleWarned;

        // Vì sao adapter không điều khiển MAX thật (in ra ở chế độ chẩn đoán).
        private string _modeReason = "";

        // ServiceRegistry gọi Initialize() khi đăng ký; chặn lần gọi thừa (core cũ gọi hai lần), nếu không mọi callback
        // của MAX bị gắn hai lần (doanh thu báo gấp đôi).
        private bool _initializeCalled;

#if APPLOVIN_MAX_ENABLED
        private bool _callbacksBound;
        private bool _sdkStarted;
        private bool _bannerCreated;
        private bool _bannerAdaptive;
        private bool _mrecCreated;
#endif

        // Quảng cáo giả lập chỉ "hiện" (và trả thưởng rewarded) trong Editor và development build. Ở bản release,
        // chế độ Mock báo không có quảng cáo: người chơi không được nhận thưởng mà không xem gì.
        private static bool Simulate => Application.isEditor || Debug.isDebugBuild;

        /// <summary>true khi package đang chờ game gọi <see cref="StartSdk"/> ("SE7ENMaxManualInit": "true").</summary>
        public bool IsWaitingForStart => _waitingForStart;

        /// <summary>true khi adapter chạy giả lập (chưa bật "SE7ENManageMax", thiếu SDK Key hoặc thiếu MAX SDK).</summary>
        public bool IsMock => _mode == Mode.Mock;

        public bool IsInitialized => _isInitialized;

        public bool CanShowBanner => _mode == Mode.Mock ? Simulate : (_mode == Mode.Real && _isInitialized && !string.IsNullOrEmpty(Config?.BannerId));
        public bool CanShowMrec => _mode == Mode.Mock ? Simulate : (_mode == Mode.Real && _isInitialized && !string.IsNullOrEmpty(Config?.MrecId));
        public bool CanShowInterstitial => CanShow(_interstitial);
        public bool CanShowRewarded => CanShow(_rewarded);
        public bool CanShowAppOpen => CanShow(_appOpen);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AutoRegister()
        {
            AdsService.Register(new AppLovinAdsAdapter());
        }

        public void Initialize()
        {
            if (_initializeCalled) return;
            _initializeCalled = true;
            Current = this;
            _cts = new CancellationTokenSource();

            AppLogger.Log("[AppLovinAdsAdapter] Khởi tạo AppLovin MAX Service...");
            Config = AppLovinConfig.LoadFromResources();
            _interstitial.AdUnitId = Config.InterstitialId ?? "";
            _rewarded.AdUnitId = Config.RewardedId ?? "";
            _appOpen.AdUnitId = Config.AppOpenId ?? "";
            _bannerColor = Config.BannerBackgroundColor;
            DiagnosticsMode.RegisterSection(DiagnosticsSectionName, FillDiagnostics);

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
                StartMock("Info*.json chưa bật \"" + AppLovinConfig.ManageMaxKey + "\": \"true\" (game tự quản lý MAX)");
                return;
            }

            if (string.IsNullOrEmpty(Config.SdkKey))
            {
                AppLogger.LogWarning("[AppLovinAdsAdapter] Không tìm thấy SDK Key trong cấu hình Info.json. Chạy ở chế độ Mock.");
                StartMock("Info*.json không có SDK Key (khoá \"SDKMax\")");
                return;
            }

#if APPLOVIN_MAX_ENABLED
            if (AppLovinPrivacy.IsAgeRestrictedUser)
            {
                StartDisabled();
                return;
            }

            if (Config.ManualInit)
            {
                _waitingForStart = true;
                _modeReason = "\"" + AppLovinConfig.ManualInitKey + "\" đang bật: chờ game gọi StartSdk()";
                AppLogger.Log("[AppLovinAdsAdapter] \"" + AppLovinConfig.ManualInitKey + "\" đang bật: chưa khởi tạo MAX, chờ game gọi " +
                    "AppLovinAdsAdapter.Current.StartSdk() sau khi đã đặt consent qua AppLovinPrivacy.");
                DiagnosticsMode.PrintSection(DiagnosticsSectionName);
                return;
            }

            InitRealSdk();
#else
            AppLogger.LogWarning("[AppLovinAdsAdapter] Project chưa có AppLovin MAX SDK (package com.applovin.mediation.ads). Chạy ở chế độ Mock. " +
                "Cài SDK ở Unity Core > Package Manager Hub > tab Plugins; nếu MAX được cài bằng .unitypackage thì thêm " +
                "APPLOVIN_MAX_ENABLED vào Scripting Define Symbols.");
            StartMock("bản build không có AppLovin MAX SDK (thiếu define APPLOVIN_MAX_ENABLED)");
#endif
        }

        /// <summary>
        /// Khởi tạo MAX khi Info*.json bật "SE7ENMaxManualInit": "true". Gọi sau khi game đã hỏi consent / tuổi và đặt
        /// qua <see cref="AppLovinPrivacy"/>. Không làm gì nếu MAX đã được khởi tạo hoặc package đang chạy Mock.
        /// </summary>
        public void StartSdk()
        {
            if (!_waitingForStart) return;
            _waitingForStart = false;

#if APPLOVIN_MAX_ENABLED
            if (AppLovinPrivacy.IsAgeRestrictedUser) StartDisabled();
            else InitRealSdk();
#endif
        }

        /// <summary>
        /// Mở Mediation Debugger của MAX (kiểm tra từng mạng đã tích hợp đúng chưa, tải thử quảng cáo từng mạng).
        /// Chỉ chạy khi package đang điều khiển MAX thật.
        /// </summary>
        public void ShowMediationDebugger()
        {
            if (_mode == Mode.Real && _isInitialized) MaxShowMediationDebugger();
            else AppLogger.LogWarning("[AppLovinAdsAdapter] Chưa mở được Mediation Debugger: MAX chưa khởi tạo xong hoặc package đang chạy Mock.");
        }

        public void Shutdown()
        {
            AppLogger.Log("[AppLovinAdsAdapter] Dừng AppLovin MAX Service.");

            // Huỷ mọi lượt chờ tải lại: sau khi dừng (kể cả thoát Play Mode) không còn lệnh nào gọi vào MAX nữa.
            if (_cts != null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
            }

#if APPLOVIN_MAX_ENABLED
            UnbindCallbacks();
#endif
            _isInitialized = false;
            _mode = Mode.None;
            _waitingForStart = false;
            _initializeCalled = false;
            _interstitial.Listener = _rewarded.Listener = _appOpen.Listener = null;
            if (ReferenceEquals(Current, this)) Current = null;
        }

        // Mọi lệnh Show/Load chạy kiểu Mock, không đụng tới MaxSdk.
        private void StartMock(string reason)
        {
            _mode = Mode.Mock;
            _isInitialized = true;
            _modeReason = reason;
            DiagnosticsMode.PrintSection(DiagnosticsSectionName);
        }

        private static string OrMissing(string value) => string.IsNullOrEmpty(value) ? "(chưa cấu hình)" : value;

        // Mục "AppLovin MAX" của báo cáo chẩn đoán: chế độ đang chạy, các ID đọc được từ Info*.json, phiên bản SDK.
        private void FillDiagnostics(DiagnosticsSection s)
        {
            string mode = _waitingForStart ? "ĐANG CHỜ StartSdk()" : _mode.ToString();
            if (_mode == Mode.Mock) mode += Simulate ? " (giả lập quảng cáo: Editor / development build)" : " (bản release: không có quảng cáo)";
            s.Add("mode", mode);
            if (!string.IsNullOrEmpty(_modeReason)) s.Add("mode_reason", _modeReason);

            s.Add("manage_max", Config.ManageMax)
                .Add("manual_init", Config.ManualInit)
                .Add("sdk_key", DiagnosticsMode.Mask(Config.SdkKey, 4, 4))
                .Add("ad_unit.app_open", OrMissing(Config.AppOpenId))
                .Add("ad_unit.banner", OrMissing(Config.BannerId))
                .Add("ad_unit.interstitial", OrMissing(Config.InterstitialId))
                .Add("ad_unit.rewarded", OrMissing(Config.RewardedId))
                .Add("ad_unit.mrec", OrMissing(Config.MrecId))
                .Add("banner", $"position={Config.BannerPosition} adaptive={Config.BannerAdaptive} color={(_bannerColor.HasValue ? "#" + ColorUtility.ToHtmlStringRGB(_bannerColor.Value) : "(không đặt)")}")
                .Add("test_device_ids", Config.TestDeviceIds.Count == 0 ? "(không có)" : string.Join(", ", Config.TestDeviceIds))
                .Add("privacy.set_by_game", $"consent={(AppLovinPrivacy.HasUserConsent.HasValue ? AppLovinPrivacy.HasUserConsent.Value.ToString() : "chưa đặt")}"
                    + $" do_not_sell={(AppLovinPrivacy.DoNotSell.HasValue ? AppLovinPrivacy.DoNotSell.Value.ToString() : "chưa đặt")}"
                    + $" age_restricted={AppLovinPrivacy.IsAgeRestrictedUser}");

            if (_mode == Mode.Real) MaxFillDiagnostics(s);
        }

        private void StartDisabled()
        {
            _mode = Mode.Disabled;
            _isInitialized = true;
            _bannerShowing = false;
            _mrecShowing = false;
            _modeReason = "người chơi dưới tuổi (AppLovinPrivacy.IsAgeRestrictedUser)";
            AppLogger.LogWarning("[AppLovinAdsAdapter] Người chơi dưới tuổi (AppLovinPrivacy.IsAgeRestrictedUser): không khởi tạo MAX, không hiển thị quảng cáo.");
            DiagnosticsMode.PrintSection(DiagnosticsSectionName);
        }

        // AppLovinPrivacy gọi mỗi khi game đổi một cài đặt quyền riêng tư.
        internal void ApplyPrivacy()
        {
#if APPLOVIN_MAX_ENABLED
            if (AppLovinPrivacy.IsAgeRestrictedUser)
            {
                if (_mode == Mode.Real)
                {
                    MaxDestroyAdViews();
                    StartDisabled();
                }
                return;
            }

            if (_mode == Mode.Disabled)
            {
                // Hết bị đánh dấu dưới tuổi: chạy lại.
                if (_sdkStarted)
                {
                    _mode = Mode.Real;
                    if (_isInitialized) LoadEverything();
                }
                else if (!_waitingForStart)
                {
                    _isInitialized = false;
                    InitRealSdk();
                }
                return;
            }

            if (_mode == Mode.Real) PushPrivacyToMax();
#endif
        }

        private Slot SlotOf(AdType type)
        {
            switch (type)
            {
                case AdType.Interstitial: return _interstitial;
                case AdType.Rewarded: return _rewarded;
                case AdType.AppOpen: return _appOpen;
                default: return null;
            }
        }

        private bool CanShow(Slot slot)
        {
            if (_mode == Mode.Mock) return Simulate;
            return _mode == Mode.Real && _isInitialized && slot.AdUnitId.Length > 0 && MaxIsReady(slot);
        }

        // Chờ một lúc; false nếu adapter đã dừng trong lúc chờ.
        private async Task<bool> WaitAsync(float seconds)
        {
            var cts = _cts;
            if (cts == null) return false;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            return ReferenceEquals(cts, _cts);
        }

#if APPLOVIN_MAX_ENABLED
        #region Real SDK Integration
        private void InitRealSdk()
        {
            try
            {
                AppLogger.Log($"[AppLovinAdsAdapter] Gắn kết AppLovin MAX SDK Key: {MaskKey(Config.SdkKey)}");

                _mode = Mode.Real;
                _modeReason = "";
                _sdkStarted = true;
                BindCallbacks();

                // Mọi cài đặt dưới đây phải có trước InitializeSdk.
                PushPrivacyToMax();
                // Chế độ chẩn đoán bật luôn log chi tiết của MAX (tag "AppLovinSdk" trong logcat).
                if (Config.VerboseLogging || DiagnosticsMode.Enabled) MaxSdk.SetVerboseLogging(true);
                if (Config.TestDeviceIds.Count > 0)
                {
                    MaxSdk.SetTestDeviceAdvertisingIdentifiers(Config.TestDeviceIds.ToArray());
                    AppLogger.Log($"[AppLovinAdsAdapter] Đã đăng ký {Config.TestDeviceIds.Count} máy test (MaxTestDeviceIds).");
                }

                ApplySdkKey(Config.SdkKey);
                MaxSdk.InitializeSdk();
            }
            catch (Exception ex)
            {
                AppLogger.LogError($"[AppLovinAdsAdapter] Lỗi khởi tạo MaxSdk: {ex.Message}. Chuyển sang chế độ Mock.");
                UnbindCallbacks();
                _sdkStarted = false;
                StartMock("MaxSdk.InitializeSdk lỗi: " + ex.Message);
            }
        }

        private static void PushPrivacyToMax()
        {
            if (AppLovinPrivacy.HasUserConsent.HasValue) MaxSdk.SetHasUserConsent(AppLovinPrivacy.HasUserConsent.Value);
            if (AppLovinPrivacy.DoNotSell.HasValue) MaxSdk.SetDoNotSell(AppLovinPrivacy.DoNotSell.Value);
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
            MaxSdkCallbacks.Interstitial.OnAdDisplayedEvent += OnInterstitialDisplayed;
            MaxSdkCallbacks.Interstitial.OnAdClickedEvent += OnInterstitialClicked;
            MaxSdkCallbacks.Interstitial.OnAdDisplayFailedEvent += OnInterstitialDisplayFailed;
            MaxSdkCallbacks.Interstitial.OnAdHiddenEvent += OnInterstitialHidden;
            MaxSdkCallbacks.Interstitial.OnAdRevenuePaidEvent += OnAdRevenuePaid;

            MaxSdkCallbacks.Rewarded.OnAdLoadedEvent += OnRewardedLoaded;
            MaxSdkCallbacks.Rewarded.OnAdLoadFailedEvent += OnRewardedLoadFailed;
            MaxSdkCallbacks.Rewarded.OnAdDisplayedEvent += OnRewardedDisplayed;
            MaxSdkCallbacks.Rewarded.OnAdClickedEvent += OnRewardedClicked;
            MaxSdkCallbacks.Rewarded.OnAdDisplayFailedEvent += OnRewardedDisplayFailed;
            MaxSdkCallbacks.Rewarded.OnAdHiddenEvent += OnRewardedHidden;
            MaxSdkCallbacks.Rewarded.OnAdReceivedRewardEvent += OnRewardedReceivedReward;
            MaxSdkCallbacks.Rewarded.OnAdRevenuePaidEvent += OnAdRevenuePaid;

            MaxSdkCallbacks.AppOpen.OnAdLoadedEvent += OnAppOpenLoaded;
            MaxSdkCallbacks.AppOpen.OnAdLoadFailedEvent += OnAppOpenLoadFailed;
            MaxSdkCallbacks.AppOpen.OnAdDisplayedEvent += OnAppOpenDisplayed;
            MaxSdkCallbacks.AppOpen.OnAdClickedEvent += OnAppOpenClicked;
            MaxSdkCallbacks.AppOpen.OnAdDisplayFailedEvent += OnAppOpenDisplayFailed;
            MaxSdkCallbacks.AppOpen.OnAdHiddenEvent += OnAppOpenHidden;
            MaxSdkCallbacks.AppOpen.OnAdRevenuePaidEvent += OnAdRevenuePaid;

            MaxSdkCallbacks.Banner.OnAdClickedEvent += OnBannerClicked;
            MaxSdkCallbacks.Banner.OnAdRevenuePaidEvent += OnAdRevenuePaid;

            MaxSdkCallbacks.MRec.OnAdClickedEvent += OnMrecClicked;
            MaxSdkCallbacks.MRec.OnAdRevenuePaidEvent += OnAdRevenuePaid;
        }

        private void UnbindCallbacks()
        {
            if (!_callbacksBound) return;
            _callbacksBound = false;

            MaxSdkCallbacks.OnSdkInitializedEvent -= OnSdkInitialized;

            MaxSdkCallbacks.Interstitial.OnAdLoadedEvent -= OnInterstitialLoaded;
            MaxSdkCallbacks.Interstitial.OnAdLoadFailedEvent -= OnInterstitialLoadFailed;
            MaxSdkCallbacks.Interstitial.OnAdDisplayedEvent -= OnInterstitialDisplayed;
            MaxSdkCallbacks.Interstitial.OnAdClickedEvent -= OnInterstitialClicked;
            MaxSdkCallbacks.Interstitial.OnAdDisplayFailedEvent -= OnInterstitialDisplayFailed;
            MaxSdkCallbacks.Interstitial.OnAdHiddenEvent -= OnInterstitialHidden;
            MaxSdkCallbacks.Interstitial.OnAdRevenuePaidEvent -= OnAdRevenuePaid;

            MaxSdkCallbacks.Rewarded.OnAdLoadedEvent -= OnRewardedLoaded;
            MaxSdkCallbacks.Rewarded.OnAdLoadFailedEvent -= OnRewardedLoadFailed;
            MaxSdkCallbacks.Rewarded.OnAdDisplayedEvent -= OnRewardedDisplayed;
            MaxSdkCallbacks.Rewarded.OnAdClickedEvent -= OnRewardedClicked;
            MaxSdkCallbacks.Rewarded.OnAdDisplayFailedEvent -= OnRewardedDisplayFailed;
            MaxSdkCallbacks.Rewarded.OnAdHiddenEvent -= OnRewardedHidden;
            MaxSdkCallbacks.Rewarded.OnAdReceivedRewardEvent -= OnRewardedReceivedReward;
            MaxSdkCallbacks.Rewarded.OnAdRevenuePaidEvent -= OnAdRevenuePaid;

            MaxSdkCallbacks.AppOpen.OnAdLoadedEvent -= OnAppOpenLoaded;
            MaxSdkCallbacks.AppOpen.OnAdLoadFailedEvent -= OnAppOpenLoadFailed;
            MaxSdkCallbacks.AppOpen.OnAdDisplayedEvent -= OnAppOpenDisplayed;
            MaxSdkCallbacks.AppOpen.OnAdClickedEvent -= OnAppOpenClicked;
            MaxSdkCallbacks.AppOpen.OnAdDisplayFailedEvent -= OnAppOpenDisplayFailed;
            MaxSdkCallbacks.AppOpen.OnAdHiddenEvent -= OnAppOpenHidden;
            MaxSdkCallbacks.AppOpen.OnAdRevenuePaidEvent -= OnAdRevenuePaid;

            MaxSdkCallbacks.Banner.OnAdClickedEvent -= OnBannerClicked;
            MaxSdkCallbacks.Banner.OnAdRevenuePaidEvent -= OnAdRevenuePaid;

            MaxSdkCallbacks.MRec.OnAdClickedEvent -= OnMrecClicked;
            MaxSdkCallbacks.MRec.OnAdRevenuePaidEvent -= OnAdRevenuePaid;
        }

        private void OnSdkInitialized(MaxSdkBase.SdkConfiguration sdkConfiguration)
        {
            _isInitialized = true;
            AppLogger.Log("[AppLovinAdsAdapter] AppLovin MAX SDK đã khởi tạo thành công!");
            if (_mode != Mode.Real) return;

            LoadEverything();
            DiagnosticsMode.PrintSection(DiagnosticsSectionName);

            // Người test yêu cầu qua tham số lúc mở app: mở trên mọi bản build. Khoá trong Info*.json thì chỉ áp dụng
            // cho development build, để lỡ quên tắt thì bản release không bật debugger lên trước mặt người chơi.
            if (DiagnosticsMode.GetLaunchFlag(MediationDebuggerLaunchArg))
            {
                MaxSdk.ShowMediationDebugger();
            }
            else if (Config.ShowMediationDebugger)
            {
                if (Debug.isDebugBuild) MaxSdk.ShowMediationDebugger();
                else AppLogger.LogWarning("[AppLovinAdsAdapter] \"" + AppLovinConfig.MediationDebuggerKey + "\" chỉ có tác dụng trong development build.");
            }
        }

        private void MaxFillDiagnostics(DiagnosticsSection s)
        {
            s.Add("max_plugin_version", MaxSdk.Version)
                .Add("max_initialized", _isInitialized);
            if (!_isInitialized) return;

            var configuration = MaxSdk.GetSdkConfiguration();
            s.Add("country", configuration == null ? "(không rõ)" : configuration.CountryCode)
                .Add("test_mode", configuration != null && configuration.IsTestModeEnabled
                    ? "BẬT (máy này nhận quảng cáo test, doanh thu 0)"
                    : "tắt")
                .Add("consent_geography", configuration == null ? "(không rõ)" : configuration.ConsentFlowUserGeography.ToString())
                .Add("privacy.in_max", $"consent={(MaxSdk.IsUserConsentSet() ? MaxSdk.HasUserConsent().ToString() : "chưa đặt")}"
                    + $" do_not_sell={(MaxSdk.IsDoNotSellSet() ? MaxSdk.IsDoNotSell().ToString() : "chưa đặt")}")
                .Add("ready", $"interstitial={ReadyText(_interstitial)} rewarded={ReadyText(_rewarded)} app_open={ReadyText(_appOpen)}");

            var networks = MaxSdk.GetAvailableMediatedNetworks();
            s.Add("mediated_networks", networks == null ? 0 : networks.Count);
            if (networks == null) return;
            foreach (var network in networks)
            {
                s.Add("network." + network.Name, $"adapter {network.AdapterVersion} | sdk {network.SdkVersion}");
            }
        }

        private string ReadyText(Slot slot)
        {
            if (slot.AdUnitId.Length == 0) return "không có ad unit";
            return MaxIsReady(slot) ? "sẵn sàng" : (slot.RetryCount > 0 ? $"đang tải (đã lỗi {slot.RetryCount} lần)" : "đang tải");
        }

        private void LoadEverything()
        {
            RequestLoad(_interstitial);
            RequestLoad(_rewarded);
            RequestLoad(_appOpen);
            MaxEnsureBanner(Config.BannerAdaptive);
        }
        #endregion

        #region Callback Handlers
        private static float RetryDelaySeconds(int retryCount) => Mathf.Pow(2, Mathf.Min(5, retryCount));

        private void OnInterstitialLoaded(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleLoaded(_interstitial);
        private void OnInterstitialLoadFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo) => HandleLoadFailed(_interstitial, errorInfo?.Message);
        private void OnInterstitialDisplayed(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleDisplayed(_interstitial);
        private void OnInterstitialClicked(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleClicked(_interstitial);
        private void OnInterstitialDisplayFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo, MaxSdkBase.AdInfo adInfo) => HandleDisplayFailed(_interstitial, errorInfo?.Message);
        private void OnInterstitialHidden(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleHidden(_interstitial);

        private void OnRewardedLoaded(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleLoaded(_rewarded);
        private void OnRewardedLoadFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo) => HandleLoadFailed(_rewarded, errorInfo?.Message);
        private void OnRewardedDisplayed(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleDisplayed(_rewarded);
        private void OnRewardedClicked(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleClicked(_rewarded);
        private void OnRewardedDisplayFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo, MaxSdkBase.AdInfo adInfo) => HandleDisplayFailed(_rewarded, errorInfo?.Message);
        private void OnRewardedHidden(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleHidden(_rewarded);

        private void OnRewardedReceivedReward(string adUnitId, MaxSdkBase.Reward reward, MaxSdkBase.AdInfo adInfo)
        {
            AppLogger.Log($"[AppLovinAdsAdapter] Người chơi đã nhận phần thưởng từ Rewarded Ad: {adUnitId}");
            _rewarded.Earned = true;

            // Quảng cáo đã đóng trước khi sự kiện này tới: báo kết quả ngay, khỏi chờ hết thời gian ân hạn.
            if (_rewarded.Hidden) Complete(_rewarded);
        }

        private void OnAppOpenLoaded(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleLoaded(_appOpen);
        private void OnAppOpenLoadFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo) => HandleLoadFailed(_appOpen, errorInfo?.Message);
        private void OnAppOpenDisplayed(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleDisplayed(_appOpen);
        private void OnAppOpenClicked(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleClicked(_appOpen);
        private void OnAppOpenDisplayFailed(string adUnitId, MaxSdkBase.ErrorInfo errorInfo, MaxSdkBase.AdInfo adInfo) => HandleDisplayFailed(_appOpen, errorInfo?.Message);
        private void OnAppOpenHidden(string adUnitId, MaxSdkBase.AdInfo adInfo) => HandleHidden(_appOpen);

        private void OnBannerClicked(string adUnitId, MaxSdkBase.AdInfo adInfo) => AdViewClicked?.Invoke(AdType.Banner, _bannerPlacement);
        private void OnMrecClicked(string adUnitId, MaxSdkBase.AdInfo adInfo) => AdViewClicked?.Invoke(AdType.Mrec, _mrecPlacement);

        private void HandleLoaded(Slot slot)
        {
            slot.Loading = false;
            slot.RetryCount = 0;
            AppLogger.Log($"[AppLovinAdsAdapter] {slot.Type} đã tải thành công: {slot.AdUnitId}");
            DiagnosticsMode.Log(DiagnosticsSectionName, $"{slot.Type} đã tải xong ({slot.AdUnitId})");
        }

        private void HandleLoadFailed(Slot slot, string message)
        {
            slot.Loading = false;
            slot.RetryCount++;
            float retryDelay = RetryDelaySeconds(slot.RetryCount);
            AppLogger.LogWarning($"[AppLovinAdsAdapter] Tải {slot.Type} thất bại ({message}). Thử lại sau {retryDelay}s (Lần {slot.RetryCount})...");
            DiagnosticsMode.Log(DiagnosticsSectionName, $"{slot.Type} TẢI LỖI ({slot.AdUnitId}): {message}. Thử lại sau {retryDelay}s (lần {slot.RetryCount})");
            RetryLoadLater(slot, retryDelay);
        }

        // Lượt chờ bị huỷ khi adapter Shutdown (kể cả lúc thoát Play Mode), nên không còn log hay lệnh gọi MAX nào
        // chạy sau khi game đã dừng.
        private async void RetryLoadLater(Slot slot, float delaySeconds)
        {
            slot.RetryPending = true;
            bool stillRunning = await WaitAsync(delaySeconds);
            slot.RetryPending = false;
            if (stillRunning) RequestLoad(slot);
        }

        private void HandleDisplayed(Slot slot)
        {
            if (slot.Listener == null || slot.Displayed) return;
            slot.Displayed = true;
            slot.Listener.Displayed?.Invoke();
        }

        private void HandleClicked(Slot slot)
        {
            slot.Listener?.Clicked?.Invoke();
        }

        private void HandleDisplayFailed(Slot slot, string message)
        {
            AppLogger.LogWarning($"[AppLovinAdsAdapter] Hiển thị {slot.Type} thất bại ({message}).");
            var listener = slot.Listener;
            slot.Listener = null;
            slot.Hidden = false;
            listener?.Failed?.Invoke(AdShowFailReason.DisplayFailed, message);
            RequestLoad(slot);
        }

        private void HandleHidden(Slot slot)
        {
            if (slot.Type == AdType.Rewarded && !slot.Earned && slot.Listener != null)
            {
                slot.Hidden = true;
                CompleteRewardedAfterGrace(slot);
            }
            else
            {
                Complete(slot);
            }

            RequestLoad(slot);
        }

        private async void CompleteRewardedAfterGrace(Slot slot)
        {
            var listener = slot.Listener;
            if (!await WaitAsync(RewardGraceSeconds)) return;
            if (ReferenceEquals(slot.Listener, listener)) Complete(slot);
        }

        // Quảng cáo đã đóng: báo kết quả cho AdsService đúng một lần.
        private void Complete(Slot slot)
        {
            var listener = slot.Listener;
            if (listener == null) return;

            bool earned = slot.Earned;
            bool displayed = slot.Displayed;
            slot.Listener = null;
            slot.Hidden = false;

            // Có mạng không báo sự kiện "đã hiển thị": quảng cáo đã đóng thì chắc chắn nó đã hiện.
            if (!displayed) listener.Displayed?.Invoke();
            listener.Closed?.Invoke(earned);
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
                // thì Firebase nhận hai event cho một lượt hiển thị.
                TrackingService.TrackRevenue(revInfo);
            }
            catch (Exception ex)
            {
                AppLogger.LogError($"[AppLovinAdsAdapter] Lỗi phân tích AdRevenue: {ex.Message}");
            }
        }
        #endregion

        #region MAX SDK Calls
        private bool MaxIsReady(Slot slot)
        {
            switch (slot.Type)
            {
                case AdType.Interstitial: return MaxSdk.IsInterstitialReady(slot.AdUnitId);
                case AdType.Rewarded: return MaxSdk.IsRewardedAdReady(slot.AdUnitId);
                case AdType.AppOpen: return MaxSdk.IsAppOpenAdReady(slot.AdUnitId);
                default: return false;
            }
        }

        private void MaxLoad(Slot slot)
        {
            switch (slot.Type)
            {
                case AdType.Interstitial: MaxSdk.LoadInterstitial(slot.AdUnitId); break;
                case AdType.Rewarded: MaxSdk.LoadRewardedAd(slot.AdUnitId); break;
                case AdType.AppOpen: MaxSdk.LoadAppOpenAd(slot.AdUnitId); break;
            }
        }

        private void MaxShow(Slot slot, string placement)
        {
            switch (slot.Type)
            {
                case AdType.Interstitial: MaxSdk.ShowInterstitial(slot.AdUnitId, placement); break;
                case AdType.Rewarded: MaxSdk.ShowRewardedAd(slot.AdUnitId, placement); break;
                case AdType.AppOpen: MaxSdk.ShowAppOpenAd(slot.AdUnitId, placement); break;
            }
        }

        // Tạo banner (ẩn; ShowBanner mới hiện). Đổi adaptive thì phải tạo lại: MAX chỉ nhận cài đặt này lúc tạo.
        private void MaxEnsureBanner(bool adaptive)
        {
            if (string.IsNullOrEmpty(Config.BannerId)) return;
            if (_bannerCreated && _bannerAdaptive == adaptive) return;

            if (_bannerCreated) MaxSdk.DestroyBanner(Config.BannerId);
            MaxSdk.CreateBanner(Config.BannerId, new MaxSdkBase.AdViewConfiguration(ToMaxPosition(Config.BannerPosition)) { IsAdaptive = adaptive });
            _bannerCreated = true;
            _bannerAdaptive = adaptive;
            if (_bannerColor.HasValue) MaxSdk.SetBannerBackgroundColor(Config.BannerId, _bannerColor.Value);
        }

        private void MaxShowBanner(string placement, bool adaptive, bool colorChanged)
        {
            bool wasCreated = _bannerCreated && _bannerAdaptive == adaptive;
            MaxEnsureBanner(adaptive);
            if (wasCreated && colorChanged && _bannerColor.HasValue) MaxSdk.SetBannerBackgroundColor(Config.BannerId, _bannerColor.Value);

            // Placement áp dụng cho các quảng cáo banner tải sau lệnh này, và được ghi vào doanh thu của chúng.
            if (!string.IsNullOrEmpty(placement)) MaxSdk.SetBannerPlacement(Config.BannerId, placement);
            MaxSdk.ShowBanner(Config.BannerId);
        }

        private void MaxHideBanner()
        {
            if (_bannerCreated) MaxSdk.HideBanner(Config.BannerId);
        }

        // MREC chỉ được tạo ở lần hiện đầu tiên, để game không dùng MREC không tốn lượt tải quảng cáo nào.
        private void MaxShowMrec(string placement, AdPosition position)
        {
            var maxPosition = ToMaxPosition(position);
            if (!_mrecCreated)
            {
                MaxSdk.CreateMRec(Config.MrecId, new MaxSdkBase.AdViewConfiguration(maxPosition));
                _mrecCreated = true;
            }
            else
            {
                MaxSdk.UpdateMRecPosition(Config.MrecId, maxPosition);
            }

            if (!string.IsNullOrEmpty(placement)) MaxSdk.SetMRecPlacement(Config.MrecId, placement);
            MaxSdk.ShowMRec(Config.MrecId);
        }

        private void MaxHideMrec()
        {
            if (_mrecCreated) MaxSdk.HideMRec(Config.MrecId);
        }

        private void MaxDestroyAdViews()
        {
            if (_bannerCreated)
            {
                MaxSdk.DestroyBanner(Config.BannerId);
                _bannerCreated = false;
            }
            if (_mrecCreated)
            {
                MaxSdk.DestroyMRec(Config.MrecId);
                _mrecCreated = false;
            }
        }

        private void MaxShowMediationDebugger() => MaxSdk.ShowMediationDebugger();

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

        private static MaxSdkBase.AdViewPosition ToMaxPosition(AdPosition position)
        {
            switch (position)
            {
                case AdPosition.TopLeft: return MaxSdkBase.AdViewPosition.TopLeft;
                case AdPosition.TopCenter: return MaxSdkBase.AdViewPosition.TopCenter;
                case AdPosition.TopRight: return MaxSdkBase.AdViewPosition.TopRight;
                case AdPosition.CenterLeft: return MaxSdkBase.AdViewPosition.CenterLeft;
                case AdPosition.CenterRight: return MaxSdkBase.AdViewPosition.CenterRight;
                case AdPosition.BottomLeft: return MaxSdkBase.AdViewPosition.BottomLeft;
                case AdPosition.BottomCenter: return MaxSdkBase.AdViewPosition.BottomCenter;
                case AdPosition.BottomRight: return MaxSdkBase.AdViewPosition.BottomRight;
                default: return MaxSdkBase.AdViewPosition.Centered;
            }
        }
        #endregion
#else
        // Không có MAX SDK: adapter không bao giờ ở chế độ Real nên các hàm dưới đây không bao giờ được gọi.
        private bool MaxIsReady(Slot slot) => false;
        private void MaxLoad(Slot slot) { }
        private void MaxShow(Slot slot, string placement) { }
        private void MaxShowBanner(string placement, bool adaptive, bool colorChanged) { }
        private void MaxHideBanner() { }
        private void MaxShowMrec(string placement, AdPosition position) { }
        private void MaxHideMrec() { }
        private void MaxShowMediationDebugger() { }
        private void MaxFillDiagnostics(DiagnosticsSection s) { }
#endif

        #region Ads Control Interface
        public AdState GetAdState(AdType type)
        {
            if (_mode == Mode.Disabled) return AdState.Disabled;

            if (_mode == Mode.Mock)
            {
                if (!Simulate) return AdState.Disabled;
                if (type == AdType.Banner) return _bannerShowing ? AdState.Showing : AdState.Ready;
                if (type == AdType.Mrec) return _mrecShowing ? AdState.Showing : AdState.Ready;
                return AdState.Ready;
            }

            // Chưa khởi tạo, hoặc đang chờ game gọi StartSdk.
            if (_mode != Mode.Real) return AdState.Loading;

            if (type == AdType.Banner)
            {
                if (string.IsNullOrEmpty(Config.BannerId)) return AdState.Disabled;
                return !_isInitialized ? AdState.Loading : (_bannerShowing ? AdState.Showing : AdState.Ready);
            }

            if (type == AdType.Mrec)
            {
                if (string.IsNullOrEmpty(Config.MrecId)) return AdState.Disabled;
                return !_isInitialized ? AdState.Loading : (_mrecShowing ? AdState.Showing : AdState.Ready);
            }

            Slot slot = SlotOf(type);
            if (slot == null || slot.AdUnitId.Length == 0) return AdState.Disabled;
            if (slot.Listener != null) return AdState.Showing;
            return _isInitialized && MaxIsReady(slot) ? AdState.Ready : AdState.Loading;
        }

        public void ShowBanner(string placement = "")
        {
            ShowBanner(placement, null);
        }

        public void ShowBanner(string placement, BannerOptions options)
        {
            _bannerPlacement = placement ?? "";
            _bannerShowing = true;

            if (options != null && options.Collapsible == true && !_collapsibleWarned)
            {
                _collapsibleWarned = true;
                AppLogger.LogWarning("[AppLovinAdsAdapter] AppLovin MAX không có banner collapsible (adapter Google của MAX không nhận tham số nào cho loại này): tuỳ chọn Collapsible bị bỏ qua.");
            }

            if (_mode == Mode.Real && _isInitialized && !string.IsNullOrEmpty(Config.BannerId))
            {
                bool colorChanged = options != null && options.BackgroundColor.HasValue && options.BackgroundColor != _bannerColor;
                if (colorChanged) _bannerColor = options.BackgroundColor;
                bool adaptive = options != null && options.Adaptive.HasValue ? options.Adaptive.Value : Config.BannerAdaptive;
                MaxShowBanner(_bannerPlacement, adaptive, colorChanged);
            }

            AppLogger.Log($"[AppLovinAdsAdapter] Show Banner | Placement: {placement}");
        }

        public void HideBanner()
        {
            _bannerShowing = false;
            if (_mode == Mode.Real) MaxHideBanner();
            AppLogger.Log("[AppLovinAdsAdapter] Hide Banner");
        }

        public void ShowMrec(string placement, AdPosition position)
        {
            _mrecPlacement = placement ?? "";
            _mrecShowing = true;

            if (_mode == Mode.Real && _isInitialized && !string.IsNullOrEmpty(Config.MrecId))
            {
                MaxShowMrec(_mrecPlacement, position);
            }

            AppLogger.Log($"[AppLovinAdsAdapter] Show MREC | Placement: {placement} | Position: {position}");
        }

        public void HideMrec()
        {
            _mrecShowing = false;
            if (_mode == Mode.Real) MaxHideMrec();
            AppLogger.Log("[AppLovinAdsAdapter] Hide MREC");
        }

        public void ShowFullscreen(AdType type, string placement, AdShowListener listener)
        {
            Slot slot = SlotOf(type);
            if (slot == null)
            {
                listener?.Failed?.Invoke(AdShowFailReason.NotSupported, null);
                return;
            }

            AppLogger.Log($"[AppLovinAdsAdapter] Show {type} | Placement: {placement}");

            if (_mode == Mode.Mock)
            {
                if (!Simulate)
                {
                    listener?.Failed?.Invoke(AdShowFailReason.NotReady, "Mock: bản release không giả lập quảng cáo");
                    return;
                }

                // Giả lập: quảng cáo "hiện" rồi đóng ngay; rewarded được nhận thưởng.
                listener?.Displayed?.Invoke();
                listener?.Closed?.Invoke(type == AdType.Rewarded);
                return;
            }

            if (_mode != Mode.Real || !_isInitialized)
            {
                listener?.Failed?.Invoke(_mode == Mode.Disabled ? AdShowFailReason.AdsDisabled : AdShowFailReason.NotInitialized, null);
                return;
            }

            if (slot.Listener != null)
            {
                listener?.Failed?.Invoke(AdShowFailReason.AlreadyShowing, null);
                return;
            }

            if (slot.AdUnitId.Length == 0 || !MaxIsReady(slot))
            {
                // Có MAX thật mà quảng cáo chưa tải xong: không hiện, rewarded không được trả thưởng.
                listener?.Failed?.Invoke(Application.internetReachability == NetworkReachability.NotReachable
                    ? AdShowFailReason.NoInternet
                    : AdShowFailReason.NotReady, null);
                RequestLoad(slot);
                return;
            }

            slot.Listener = listener ?? new AdShowListener();
            slot.Displayed = false;
            slot.Earned = false;
            slot.Hidden = false;

            try
            {
                MaxShow(slot, placement);
            }
            catch (Exception ex)
            {
                slot.Listener = null;
                AppLogger.LogError($"[AppLovinAdsAdapter] Lỗi gọi hiển thị {type}: {ex.Message}");
                listener?.Failed?.Invoke(AdShowFailReason.DisplayFailed, ex.Message);
            }
        }

        // Ba hàm kiểu cũ của IAdsService: callback luôn được gọi đúng một lần, dù quảng cáo có hiện hay không.
        public void ShowInterstitial(string placement, Action onClosed = null)
        {
            ShowFullscreen(AdType.Interstitial, placement, new AdShowListener
            {
                Failed = (reason, message) => onClosed?.Invoke(),
                Closed = earned => onClosed?.Invoke()
            });
        }

        public void ShowRewarded(string placement, Action<bool> onReward = null)
        {
            ShowFullscreen(AdType.Rewarded, placement, new AdShowListener
            {
                Failed = (reason, message) => onReward?.Invoke(false),
                Closed = earned => onReward?.Invoke(earned)
            });
        }

        public void ShowAppOpen(string placement, Action onClosed = null)
        {
            ShowFullscreen(AdType.AppOpen, placement, new AdShowListener
            {
                Failed = (reason, message) => onClosed?.Invoke(),
                Closed = earned => onClosed?.Invoke()
            });
        }

        // Tải quảng cáo cho một loại, trừ khi đang tải hoặc đang chờ tới lượt thử lại.
        private void RequestLoad(Slot slot)
        {
            if (_mode != Mode.Real || slot.AdUnitId.Length == 0) return;
            if (slot.Loading || slot.RetryPending) return;

            slot.Loading = true;
            MaxLoad(slot);
        }
        #endregion
    }
}
