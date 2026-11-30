# Changelog

All notable changes to this package will be documented in this file.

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
