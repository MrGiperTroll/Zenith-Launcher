<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.7/ZenithLauncher_Setup_v1.3.7.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.7/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md).

### Launch & Settings

- Fixed Forge **Latest (Auto)** picking older builds instead of the newest version (such as `47.4.10` over `47.4.9`).
- Fixed resolution values shifting unexpectedly when entering custom dimensions with **Lock aspect ratio** enabled.

### Catalog & Content

- Fixed CurseForge world downloads so maps always extract cleanly into their own folder in `saves/` instead of leaving raw `.zip` files or overwriting existing saves.
- Installing mods from the catalog into your selected profile now automatically installs required dependencies, updates the **Installed** state right away, and respects the exact version you picked (including for data packs and modpacks).

### Worlds, Crash Doctor, Accounts & Updater

- Fixed Crash Doctor showing false missing-dependency, wrong-loader, and Minecraft version warnings on Forge modpacks (including space-separated ranges like `>=1.20 <=1.20.1`, Modrinth inline `mods.toml` packs, MC-prefixed mod versions, and bundled Jar-in-Jar libraries), and stopped static-audit cards from burying explicit crash causes.
- Renaming a world now actually saves the new name to the world's `level.dat`, and desktop world shortcuts now launch straight into the selected world.
- Closing the browser during sign-in now cancels quietly instead of showing an error banner.
- You can now cancel an active launcher update download directly from the update dialog.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.3.6...v1.3.7
