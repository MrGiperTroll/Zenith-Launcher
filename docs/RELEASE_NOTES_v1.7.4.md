<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.4/ZenithLauncher_Setup_v1.7.4.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.4/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). Portable build: [ZenithLauncher_Portable_v1.7.4.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.4/ZenithLauncher_Portable_v1.7.4.zip).

### Fixes

- **Modpack installed status by game version**: Filtering the catalog by a Minecraft version (for example `1.21.3`) no longer marks a modpack as **Installed** if you only have it installed for a different version. Deleting from the filtered card also targets the matching version.
- **Multiple versions selected in filter**: When two or more Minecraft versions are selected at once, clicking **Install** on a modpack opens its **Versions** tab pre-filtered to those versions so you can pick the exact build. The card only displays **Installed** when all selected versions are installed.
- **Version filter carried into project details**: Opening a project from the global catalog now pre-selects your chosen Minecraft version(s) inside its **Versions** tab.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.7.3...v1.7.4
