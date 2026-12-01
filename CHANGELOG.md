# Changelog

All notable changes to this package will be documented in this file.

## [1.1.0] - 2026-12-01
Needs `com.se7en.core` 1.1.0. The adapter now implements `IAdsServiceExtended`.

### Fixed
- In mock mode (the default while `SE7ENManageMax` is off, also when the SDK key or the MAX SDK is missing) `ShowRewarded` granted the reward at once, in release builds too: a release that called `AdsService.ShowRewarded` without the package managing MAX gave players the reward with no ad. Mock ads are now simulated only in the Editor and in development builds. In a release build every `CanShow*` is `false` and `ShowRewarded` returns `false`.
- Load retries used `async void` with `Task.Delay` and kept running after `Shutdown()` and after leaving Play mode, logging failures and calling MAX while nothing was playing. Each wait is now cancelled through a `CancellationToken` when the adapter shuts down. A show call for an ad that is not loaded no longer starts a second load while a load or a retry is pending.
- A rewarded ad's result was reported when the reward event arrived, while the ad was still on screen, and a reward event arriving just after the ad closed was reported as "no reward". The result is now reported once, when the ad closes; if the reward event has not arrived yet the adapter waits 0.5 s for it.

### Added
- Privacy: `AppLovinPrivacy.SetHasUserConsent`, `SetDoNotSell` and `SetAgeRestrictedUser`, applied before `MaxSdk.InitializeSdk` and again whenever they change. With `"SE7ENMaxManualInit": "true"` in `Info*.json` the package waits for `AppLovinAdsAdapter.Current.StartSdk()`, so a game can ask for consent or age first. MAX SDK 13 and later have no age-restricted flag (AppLovin does not serve child users), so for an age-restricted user the package does not initialize MAX and shows no ads; the flag is kept in PlayerPrefs for later sessions.
- MREC: `"MREC"` ad unit key in `Info*.json` (also a field in the Setup window), shown through `AdsService.ShowMrec(placement, position)` / `HideMrec()`. The MREC is created on its first show, so a game that never shows one requests none. MREC clicks and revenue are reported.
- Display, click and failure reporting: the adapter binds MAX's `OnAdDisplayedEvent` and `OnAdClickedEvent` for interstitial, rewarded and app open ads and `OnAdClickedEvent` for banner and MREC. `AdsService` (core 1.1.0) turns them into the `show_*_ads` / `_success` / `_click` analytics events, `OnAdDisplayed` / `OnAdClicked`, and counts an ad only once it is displayed. A show call that cannot display reports why (`NotInitialized`, `NotReady`, `NoInternet`, `AlreadyShowing`, `DisplayFailed`, `AdsDisabled`).
- `AdsService.GetAdState` reports `Loading` / `Ready` / `Showing` per ad format from MAX, and `Disabled` for a format with no ad unit.
- Banner: `ShowBanner(placement)` now passes the placement to MAX (`SetBannerPlacement`; it applies to banner ads loaded after the call, and is reported with their revenue), so each screen can use its own. New `Info*.json` keys `"BannerColor"` (`Black`, `White` or `#RRGGBB`; the existing `BannerColor` setting was never read) and `"BannerAdaptive"` (`true` by default, as in MAX). `BannerOptions.Adaptive` / `BackgroundColor` override them per call; changing `Adaptive` recreates the banner.
- Testing: `Info*.json` keys `"MaxTestDeviceIds"` (JSON array or comma-separated advertising IDs, registered before init), `"MaxVerboseLogging"` and `"MaxMediationDebugger"` (opens the Mediation Debugger after init, development builds only), and `AppLovinAdsAdapter.Current.ShowMediationDebugger()`.

- Diagnostics (core `DiagnosticsMode`, launch argument `se7en_debug`): an `AppLovin MAX` section with the mode the adapter runs in and why, the masked SDK key, every ad unit ID, banner settings, test device IDs, privacy flags, MAX plugin version, country, whether MAX test mode is on, and each mediated network with its adapter and SDK version; a line for every ad load success or failure; MAX verbose logging is turned on. The launch argument `se7en_max_debugger` opens the Mediation Debugger after init on any build.

### Not supported
- Collapsible banners: `BannerOptions.Collapsible` is ignored with one warning. AppLovin's Google adapter (checked in `AppLovin-MAX-SDK-Android`, `GoogleMediationAdapter.java`) reads no collapsible parameter, so MAX cannot request AdMob collapsible banners.

## [1.0.6] - 2026-12-01
### Fixed
- With `"SE7ENManageMax": "true"` and the AppLovin MAX SDK installed, the package never initialized MAX and never loaded or showed an ad. The adapter looked up every `MaxSdk` method by reflection, but those methods are static members of `MaxSdk`'s base class (`MaxSdkAndroid` / `MaxSdkiOS` / `MaxSdkUnityEditor`), which `Type.GetMethod` does not return, and several signatures did not match (`InitializeSdk`, `CreateBanner`, `ShowInterstitial`…). Every lookup returned `null`, so each call was skipped without an error and `AdsService.CanShow*` stayed `false`. The adapter now calls the MAX API directly, compiled under `APPLOVIN_MAX_ENABLED`; `Unity.AppLovin.asmdef` references `MaxSdk.Scripts`. Tested with `com.applovin.mediation.ads` 8.7.1.
- In a player build the whole `Unity.AppLovin` assembly was removed by managed code stripping, so on a device the adapter never registered and `AdsService` stayed on its mock provider. Nothing references the assembly (the adapter registers itself with `[RuntimeInitializeOnLoadMethod]`), and Unity does not read the `link.xml` shipped inside a package. The assembly is now marked `[assembly: AlwaysLinkAssembly]`.
- `Initialize()` ran twice (`AdsService.Register` calls it, then `ServiceRegistry.Register` calls it again), so each MAX callback was bound twice. It now runs once, and `Shutdown()` removes the callbacks.
- The banner was never created, and `BannerPosition` was converted to MAX's enum by number although the two enums have a different order (`BottomCenter` became `CenterRight`). It is now converted by name.
- A rewarded ad's reward event has a struct parameter (`MaxSdkBase.Reward`); it was bound through reflection to a handler taking `object`. It is now bound with its real type.
- When an interstitial, rewarded or app open ad failed to display, the game's callback was never called. It is now called (`false` for rewarded) and the ad is loaded again.
- `ShowRewarded` on the adapter no longer grants the reward when the MAX SDK is running but no rewarded ad is loaded.
- Each impression was reported both through `TrackingService.TrackRevenue` and as an `ad_impression` event through `AnalyticsService`. With `com.se7en.firebase` installed, Firebase received two `ad_impression` events per impression, and Adjust received an event whose token is the text "ad_impression". Revenue now goes through `TrackingService` only.
- Ad revenue carried `CountryCode` "US" for every impression; it now uses the country MAX reports (still "US" when MAX reports none).

### Changed
- The interstitial, rewarded and app open placement is passed to MAX, so `AdRevenueInfo.Placement` is filled.
- **Lưu Cấu Hình Vào Resources** also writes the SDK Key to AppLovin Integration Manager (`AppLovinSettings`) when the MAX SDK is installed. AppLovin deprecated `MaxSdk.SetSdkKey`; the adapter still calls it while it exists.
- The log shows the SDK Key masked.
- A project that installs MAX from a `.unitypackage` instead of UPM must add `APPLOVIN_MAX_ENABLED` to Scripting Define Symbols; without it the adapter runs in mock mode and logs why.

## [1.0.5] - 2026-11-30
### Fixed
- `Info*.json` keys are now read and written only at the top level of the file and with exact case (new `AppLovinInfoJson`, used by both the runtime and the Setup window). Games often keep their own nested data in the same file, for example `"data": { "max": { "sdkKey": …, "banner": … } }`. Earlier versions searched the whole file ignoring case: the `SdkKey` alias picked up the game's nested `sdkKey` (so the package started MAX even though the file had no `SDKMax`), and 1.0.4's **Lưu Cấu Hình Vào Resources** could overwrite the game's nested `sdkKey` / `banner`. Use 1.0.5 instead of 1.0.4.

## [1.0.4] - 2026-11-30
### Fixed
- Ad revenue was reported twice in games that run their own AppLovin MAX code. The package read `SDKMax` from `Info*.json` and initialized MAX a second time; MAX revenue callbacks are global static events, so the package also reported revenue for the game's own ads. The package now initializes MAX and binds revenue callbacks only when `Info*.json` has `"SE7ENManageMax": "true"` (new checkbox in the Setup window). Default is off: `AdsService` runs in mock mode and logs why.
- **Lưu Cấu Hình Vào Resources** overwrote the whole `Info*.json`, deleting other keys such as `AdjustToken`. It now updates only the AppLovin keys and keeps the rest of the file.
- Removed **Copy Android AAR Plugins** and `LibAar~/ads_resource.aar`. The AAR had backslash path separators and a malformed `values.xml`, which broke Android builds, and nothing in the package used its resources. The Setup window offers to delete an `Assets/Plugins/Android/ads_resource.aar` left by older versions.

### Changed
- The Setup window opens the config file the game already uses (`Info_Android.json`, then `Info.json`, then `Info_iOS.json`) and reloads the values when switching file, instead of always starting on `Info.json`.
- Config values also accept unquoted `true` / `false` / numbers.

## [1.0.3] - 2026-11-30
### Changed
- `author.name` is now `SE7EN` (was `joukyuu`), so Unity Package Manager lists the package under "Packages - SE7EN".

## [1.0.2] - 2026-11-30
### Fixed
- Removed `LibAar~.meta` and `Samples~.meta`: Unity ignores folders ending in `~`, so their `.meta` caused "A meta data file (.meta) exists but its folder ... can't be found" warnings on install.

## [1.0.1] - 2026-11-30
### Changed
- Package renamed from `com.unity.applovin` to `com.se7en.applovin` and now depends on `com.se7en.core`. The GitHub repository was renamed to `thoxuong92/com.se7en.applovin`. First published under the new name as 1.0.0 on 2026-11-30.
- Published to the SE7EN UPM registry `https://upm.se7engames.com`. The `Publish UPM` workflow publishes every new version pushed to `main`.

### Fixed
- `AppLovinEditorWindow` copies `ads_resource.aar` from `Packages/com.se7en.applovin/LibAar~/` (the path followed the old package name).
- Added the missing `LICENSE.meta`; Unity ignored the file when the package was installed.

## [1.0.0] - 2026-08-25
### Added
- Standardized package structure for Unity Package Manager (UPM).
- Integrated `AppLovinAdsAdapter` implementing `Unity.Core.Services.Ads.IAdsService`.
- Automatic Impression-Level Ad Revenue integration with `Unity.Core.Services.Tracking.TrackingService`.
- Editor window `AppLovinEditorWindow` for Ad Units config, Scoped Registries setup and Android AAR management.
- Added `link.xml` for IL2CPP stripping safety.
