<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.1/ZenithLauncher_Setup_v1.6.1.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.1/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md).

### Stability & Data Safety

- **Safer custom data folder (`.zenith`)**: Switching or resetting the data folder now applies cleanly after restart across all parts of the launcher, saves pending settings before copying, checks free disk space and active games, skips log/temp files and linked folders, and locks the option when `ZENITH_APPDATA_DIR` is set.
- **Protected accounts, plugin settings & cache**: Temporarily locked or corrupted `accounts.json`, `plugins_state.json`, and skin library files are backed up instead of wiped, login tokens are never written unencrypted if Windows encryption fails, **Clear Cache** keeps crash logs and saved content records, and world backups keep the previous archive if creating a new one fails.
- **Profile & modpack rollback fixes**: Reordering profiles never drops entries, inline renaming rejects empty or duplicate names without breaking saved profiles, profile deletion checks linked parent folders, custom Java paths stay saved when a drive is temporarily disconnected, and failed modpack updates restore moved files and version info properly.

### Security, Launch & Downloads

- **Safer imports, shortcuts & links**: Imported MultiMC/Prism profiles no longer run custom Java executables or unsafe launch flags, desktop shortcuts are created directly without temporary PowerShell scripts, and links in catalog descriptions only open `http://` and `https://` pages.
- **Verified downloads & updates**: Launcher updates block downgrades, confirm the release tag and file hash again before running, and check the Windows PowerShell path. Mod, modpack, Java, `authlib-injector`, Forge, and NeoForge downloads verify file hashes where available and block unsafe redirects.
- **Plugin & Crash Doctor hardening**: Crash Doctor is now turned off by default on fresh installs (you can enable it anytime in **Settings → Plugins**; existing setups keep their setting). Permission prompts stay on top and temporarily revert plugin theme overrides (including when two prompts overlap), approved plugins are checked against the exact reviewed file, launch flag and file limits are tighter, and Crash Doctor strips more personal paths and tokens before optional AI analysis while keeping fixes inside the active profile.

### Themes & Interface

- Fixed sidebar icons and labels in **Settings** and **Edit Instance**, theme card borders and labels, the highlighted **Apply** button border, and author profile cards so they update immediately when switching between Dark, Light, Material You, and custom themes.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.6.0...v1.6.1
