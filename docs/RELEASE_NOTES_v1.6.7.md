<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.7/ZenithLauncher_Setup_v1.6.7.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.7/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md).

### Launch, Java & Mod Loaders

- Fixed Fabric, Quilt, Forge, NeoForge, and OptiFine profiles picking up native DLLs from the wrong Minecraft version instead of their base version, and filtered out 32-bit native libraries.
- Stopped adding default G1GC flags when a profile already picks another garbage collector (like ZGC or Shenandoah), preserved Java 8 experimental flags, and validated Java paths and major versions across all version slots.
- Fixed picking a specific OptiFine build (previously failed with 404), fixed legacy OptiFine launch arguments on Minecraft 1.12.2 and older, and fixed NeoForge version matching for 1.20 and 26.x.y releases.
- Expanded token redaction in launch logs and handled redirect downgrades and failed mirror checksums more reliably.

### Catalog, Mods & Compatibility

- Fixed **Add to Instance** sending swapped version and loader filters to Modrinth, and required choosing a world before installing a datapack.
- Kept installing into the profile that was selected when you clicked Install, even if you switch profiles while the download is still starting.
- Preserved file checksum verification when picking a specific version or updating a modpack, and backed up the previous tracked `.jar` when a required dependency updates under a new filename.
- Fixed reading metadata for disabled mods, Forge/NeoForge `mods.toml` files, and compatibility conflict checks.

### Worlds, Imports, Accounts & UI

- Switched `servers.dat` and `level.dat` text handling to Minecraft's Modified UTF-8 format and preserved `§` colors and unset resource-pack prompt choices.
- Kept profile IDs and modpack links intact when renaming folders externally, enforced size/type checks on imported icons and manifests, and stopped duplicate lines in the profile log viewer.
- Encrypted saved CurseForge API keys with Windows DPAPI, skipped unreadable encrypted account tokens instead of sending them to sign-in servers, fixed Discord status reconnecting after Discord restarts, fixed Reset buttons in profile settings, and stopped duplicate capes in the skin manager.

### Security & Plugins

- Blocked plugins with full filesystem access from reading or modifying `launcher_config.json`, `data_root.txt`, and plugin state backups.
- Closed launch-argument and local-network bypasses across plugins, downloads, imports, and server pings, and fixed unloading leaks in the background particles plugin.
- Improved optional AI Crash Doctor requests (using the actual launched Java version, keeping Cyrillic logs within size limits, and ignoring old crash reports from earlier sessions) and added rate limits and request-size caps to the proxy worker.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.6.6...v1.6.7
