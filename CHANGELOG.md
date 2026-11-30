# Changelog

All notable changes to this package will be documented in this file.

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
