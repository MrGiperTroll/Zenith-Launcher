# Changelog

All notable changes to Zenith Launcher will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.2.0] - 2026-12-14

### Added
- **Unified Modrinth + CurseForge Catalog:** Merged the legacy per-instance Content Browser into a single unified catalog supporting both global browsing and profile-targeted installs for mods, modpacks, resource packs, shaders, and world-scoped datapacks.
- **1-Click Content Updates:** Check and update installed mods, resource packs, shader packs, and datapacks directly inside any profile with journaled rollback on failure.
- **In-Place & Clone Version Migration:** Switch a profile's Minecraft version and mod loader in place or as a cloned profile ("Create as new profile"), with automatic mod compatibility checking and rollback.
- **Live Profile Folder Sync:** Automatic background synchronization for active profile folders and content lists with in-place diffing.
- **Virtualized Log Viewer:** Virtualized instance log viewer that preserves live game logs after the game exits.

### Changed
- **Mod Dependency & Version Matching:** Unified mod installation graph resolves required dependencies recursively with cycle checks and enforces strict Minecraft version and loader matching when adding mods to a profile.
- **Crash Doctor & Plugin Hardening:** Isolated parallel game log sessions, non-blocking plugin log delivery queue, and asynchronous `BeforeGameLaunch` Promise awaiting.
- **Client Multiplayer Focus:** Streamlined the Servers section to focus cleanly on client `servers.dat` management with live pinging and NBT icon size validation.
- **Performance & UI Polish:** Lazy-loaded project gallery images, smoother scrolling with reduced layout passes, dynamic shadow resources, and native `ToggleSwitch` animations.
- **Automated Test Coverage:** Expanded automated verification to 233 unit and headless Avalonia UI tests and enforced Release test execution in `Build-Installer.ps1`.

### Fixed
- Hardened profile deletion, shared-profile preservation, world-swap rollback, and atomic profile/config writes to prevent data loss.
- Prevented Jint out-of-memory errors during Fabric Jar-in-Jar scanning and improved Fabric compatibility diagnostics.
- Fixed download resilience with HTTP Range resume, serialized game log disk flushing, and accurate cache cleanup byte reporting.
- Fixed memory leaks from cancelled catalog pages, shell timers, and undisposed gallery bitmaps.

## [1.1.4] - 2026-12-12

### Added
- **JS & .NET Plugin System:** Introduced extensible JavaScript (`Jint`) and collectible `.NET` (`.dll`) plugins with capability permissions, passive AST/PE inspection, trust confirmation dialogs, UI slots, and declarative modals.
- **Bundled Crash Doctor v2:** Live game log monitoring, Forge and Fabric mod error diagnostics, exit-zero crash detection, and tiered dependency auto-fixes.
- **Plugin API v2 & Guide:** Added mod compatibility audit, catalog resolution, and Java inventory APIs with automatic SHA-256 sync of `PLUGINS_AI_GUIDE.md`.
- **Architecture Map:** Added `ARCHITECTURE.md` and modularized major subsystems across `Services/`, `ViewModels/`, and `Views/`.

### Fixed
- Persisted RAM slider changes reliably on detach and smoothed the bottom launch bar progress transition.
- Fixed bundled plugin staging wildcard paths in the Windows installer build script.

## [1.1.3] - 2026-11-28

### Added
- **Live Theme Switching:** Completed migration of UI brushes to `{DynamicResource}` so themes and accent colors apply immediately without restarting.
- **Launch Cancellation:** Added clean cancellation during pre-launch preparation and unified Java runtime selection.

### Changed
- Switched content downloads to streaming I/O and removed blocking garbage collection pauses.
- Added atomic JSON writes and cross-service synchronization for instances and accounts.

### Fixed
- Added Zip-Slip archive extraction protection during modpack and instance imports.
- Fixed missing profile folder creation before opening in Windows Explorer and improved Java path display.

## [1.1.2] - 2026-11-26

### Added
- **Interactive Weather & Particle Physics:** Added snow drift accumulation with cursor interaction and falling sakura leaf physics, plus collapsible particle controls in Settings.
- **Full 6-Language Audit:** Completed localization parity across English, Ukrainian, Russian, Turkish, German, and French.

### Fixed
- Eliminated particle switching lag, tab transition flicker, and snow drift edge jitter.

## [1.1.1] - 2026-11-25

### Added
- **Composite UI Animation System:** Added smooth GPU-composited transitions, catalog skeleton loaders, and Minecraft particle sprites.
- **Tray & Appearance Controls:** Added system tray behavior options, UI scale percentage input in Appearance, and screenshot gallery lightbox.

### Fixed
- Fixed Minecraft 1.8.9 launch compatibility and added mitigation for CVE-2026-114938.
- Preserved explicitly user-selected Java paths instead of overriding them automatically.
- Fixed UTF-8 path handling and tray shutdown during auto-updates.

## [1.1.0] - 2026-11-24

### Changed
- Rebranded and refactored the codebase into `ZenithLauncher` with modular ViewModels, Views, and localized language dictionaries.
- Migrated legacy application paths cleanly to `%AppData%\.zenith\`.

## [1.0.9] - 2026-11-10

### Changed
- Replaced the category sidebar with a compact dropdown filter in the content browser toolbar.
- Compacted the Add to Instance dialog layout and improved click targets.
- Moved the Modrinth/CurseForge source badge to the right of the action button.
- Optimized startup time with asynchronous Discord RPC initialization and deferred background checks.

### Fixed
- Fixed category filtering for resource packs, shaders, and mods across Modrinth and CurseForge.
- Fixed vertical layout jitter during tab switching and content loading.
- Fixed gray hover state regression on primary buttons and duplicate results when searching both providers simultaneously.

## [1.0.5] - 2026-10-11

### Added
- Update dialog showing release notes, version jump, and live download progress.
- Dark-themed installer with automatic restart after update.

### Fixed
- Fixed memory growth on the Servers page, background particle UI freezes, and saved theme flashing on startup.

## [1.0.3] - 2025-08-25

### Changed
- Launcher title bar displays the current version.
- Improved silent installer flags for smoother background updates.

## [1.0.2] - 2025-08-25

### Changed
- Streamlined update notification window and silent installer update flow across all 6 languages.

### Fixed
- Fixed Discord Rich Presence release link and versioned update installer filename.

## [1.0.1] - 2025-08-25

### Fixed
- Corrected repository clone URL and updated project metadata.

## [1.0.0] - 2025-08-25

### Added
- Initial release of Zenith Launcher on .NET & Avalonia UI with multi-account authentication (Microsoft, Ely.by, Offline), DPAPI token encryption, Modrinth & CurseForge modpack browsing, Fabric/Forge/NeoForge/Quilt/OptiFine support, Java runtime management, Discord Rich Presence, crash analysis, auto-updates, 6-language localization, and an Inno Setup 6 dark-mode Windows installer.

[Unreleased]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.2.0...HEAD
[1.2.0]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.4...v1.2.0
[1.1.4]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.3...v1.1.4
[1.1.3]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.2...v1.1.3
[1.1.2]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.9...v1.1.0
[1.0.9]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.8...v1.0.9
[1.0.5]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.4...v1.0.5
[1.0.3]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.2...v1.0.3
[1.0.2]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/MrGiperTroll/Zenith-Launcher/commits/v1.0.0
