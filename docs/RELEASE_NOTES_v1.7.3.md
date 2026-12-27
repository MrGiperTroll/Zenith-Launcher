<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.3/ZenithLauncher_Setup_v1.7.3.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.3/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). Portable build: [ZenithLauncher_Portable_v1.7.3.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.3/ZenithLauncher_Portable_v1.7.3.zip).

### Fixes

- **Older Forge profiles (1.8.9, 1.7.10, 1.9, 1.7.2)**: Fixed the `Could not fetch an official installer checksum.` error when launching older Forge builds that use a game-version suffix on Forge's servers, and reused already installed profiles on later launches instead of downloading them again.
- **Modpack version filter on install**: Clicking **Install** on a modpack in the catalog now installs a build matching the Minecraft version selected in the filter (such as `1.8.9`) instead of always picking the latest release overall.
- **Versions table header**: Removed the border and background highlight behind the **Version** and other sort headers in a project's **Versions** tab so they can be clicked cleanly.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.7.2...v1.7.3
