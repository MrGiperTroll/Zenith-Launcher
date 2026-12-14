<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.2.0/ZenithLauncher_Setup_v1.2.0.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Checksums are in `SHA256SUMS.txt` below. See [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md) for verification and SmartScreen details.

### What's New

- **Search Modrinth and CurseForge in one catalog:** Browse mods, modpacks, resource packs, shaders, and datapacks from both platforms in one place — either globally or straight from an open profile to install directly into it.
- **1-click content updates:** Check for updates and upgrade installed mods, resource packs, shaders, and datapacks inside any profile, with automatic rollback if an update fails.
- **Change Minecraft version and mod loader:** Switch a profile's Minecraft version or mod loader right in the profile editor, or turn on **Create as new profile** to migrate on a safe copy while checking which mods are compatible.
- **Automatic profile and folder sync:** Adding, editing, or deleting profile folders or mod files on disk now updates automatically in the launcher.
- **Faster game log viewer:** Large Minecraft logs scroll smoothly without lag and stay visible after the game closes or crashes.
- **Focused multiplayer server list:** Removed the old hidden local server hosting tab so the Servers section stays dedicated to your multiplayer server list.

### Stability & Data Safety

- Deleting a Shared or Family profile no longer removes worlds that are still used by other profiles, and shared profiles no longer vanish on reload.
- Swapping or restoring worlds now rolls back cleanly if a file operation fails midway.
- Uninstalling a modpack or removing content now targets the exact profile or file — deleting one pack no longer touches another profile with a similar name, and removing a mod like `sodium` no longer affects `sodium-extra`.
- Manually copying a profile folder on disk no longer causes edits to overwrite the original profile.
- Interrupted modpack downloads and imports are no longer marked as installed until every file finishes cleanly.
- Installing a mod now downloads all required dependencies automatically and strictly matches your profile's Minecraft version and mod loader.
- Large modpack and file downloads now resume from where they stopped after a network drop instead of starting over.
- Fixed multiplayer server list (`servers.dat`) deletion matching, prevented oversized server icons from corrupting server entries, and protected server edits against incomplete writes.
- Profile edits, settings changes, and ZIP exports now save safely without losing pending changes or leaving half-written files behind.
- Fixed cache cleanup showing inaccurate freed-space totals.

### Launch, Java & Accounts

- Cancelling a launch and starting Minecraft again right away now works cleanly without getting stuck.
- If Minecraft closes immediately after starting, the launcher no longer stays stuck showing "Running".
- Added support for Java 11 and Java 16 slots and made sure automatic Java selection never overwrites a custom Java path you set.
- Made automatic Java installation safer and fixed launching when folder paths or JVM arguments contain spaces.
- Launching a profile from a desktop shortcut now forwards cleanly to an already open launcher window.
- Adding a second Microsoft account now opens the account picker so you can sign in to a new account instead of reusing the current one.

### Performance, UI & Plugins

- Fixed memory leaks when browsing the catalog, opening project galleries, or switching between pages.
- Smoother scrolling in the catalog and faster console updates when Minecraft writes heavy log output.
- Pressing `Space` or `Enter` in Settings or modal dialogs no longer accidentally starts Minecraft.
- Update checks now show a clear error when the network is unavailable instead of reporting that you are up to date.
- Shadows, toggle switches, and controls now follow the active theme's colors across all themes.
- Running multiple game sessions at the same time no longer mixes logs in Crash Doctor, and Crash Doctor no longer runs out of memory when checking large Fabric mods with bundled sub-mods.
- Slow plugins no longer hold up game log reading, and plugins with pre-launch tasks finish properly before Minecraft starts.
- Finished translating remaining status and operation messages across all 6 languages (English, Ukrainian, Russian, Turkish, German, French).

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.4...v1.2.0
