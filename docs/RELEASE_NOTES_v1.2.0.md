<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.2.0/ZenithLauncher_Setup_v1.2.0.exe">
    <img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/>
  </a>
</p>

> **Verify integrity (SHA-256):** Run `Get-FileHash .\ZenithLauncher_Setup_v1.2.0.exe -Algorithm SHA256` in PowerShell and compare with `6713833a0af2e4990328d8c0eea2a4a2ee74a37ff0b94252842a053dc6ddcdd9` (also in `SHA256SUMS.txt` below). Windows SmartScreen may warn on unsigned open-source installers — see [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md) for details.

### What's New

- **Unified Modrinth + CurseForge Catalog:** Browse and install mods, modpacks, resource packs, shaders, and world-scoped datapacks from both Modrinth and CurseForge in one unified catalog — globally or targeted directly at an open profile.
- **1-Click Content Updates:** Check for updates and upgrade installed mods, resource packs, shaders, and datapacks directly inside any profile, with automatic rollback if an update fails.
- **In-Place & Clone Version Migration:** Upgrade or switch a profile's Minecraft version and mod loader right inside the profile editor, or choose **Create as new profile** to migrate safely on a copy while checking mod compatibility.
- **Live Profile Sync & Virtualized Logs:** Active profile folders now sync automatically with the UI, and the redesigned virtualized log viewer stays fast on large logs and keeps your output visible after Minecraft exits.

### Improvements

- **Smarter Dependency & Version Matching:** Installing a mod now resolves its full required dependency tree automatically and enforces strict Minecraft version and mod loader matching when adding content to a profile.
- **Crash Doctor & Plugin Runtime:** Game log sessions are now isolated per launch with a non-blocking plugin log queue, reliable `BeforeGameLaunch` Promise support, and stronger Fabric Jar-in-Jar diagnostics.
- **Smoother UI & Lower Memory Usage:** Project gallery images now lazy-load as you scroll, smooth scrolling performs less layout work, shadows follow the active theme dynamically, and `ToggleSwitch` animations feel native.
- **Download Resilience:** Large modpack and content downloads now resume cleanly via HTTP Range requests and validate files before publishing.
- **233 Automated Tests:** Backed by a full 233-test unit and headless UI verification suite covering storage, catalog installs, migrations, launch isolation, and plugins.

### Bug Fixes

- Protected shared profiles, world swaps, profile deletions, and config saves against partial writes or accidental data loss.
- Fixed memory leaks from cancelled catalog pages, undisposed gallery bitmaps, and background timers.
- Fixed an out-of-memory issue in Crash Doctor when scanning large Fabric Jar-in-Jar mods.
- Fixed multiplayer server list (`servers.dat`) deletion matching and added NBT icon size validation to prevent corrupting server entries.
- Fixed cache cleanup reporting inaccurate freed-space totals and fixed account sign-in concurrency issues.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.4...v1.2.0
