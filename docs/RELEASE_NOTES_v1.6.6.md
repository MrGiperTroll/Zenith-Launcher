<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.6/ZenithLauncher_Setup_v1.6.6.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.6/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md).

### Fixed

- **Windows x64 native libraries**: Ignored non-x64 native archives (`arm64`, `aarch64`, `x86`, `win32`, `i686`) during extraction so they cannot block x64 DLLs, and cleared outdated DLLs from the profile's `natives` folder when switching Minecraft versions.
- **NeoForge 1.20.1**: Replaced the broken `20.1.63` fallback with real `1.20.1-47.1.x` builds from `net/neoforged/forge`, verified against official NeoForged checksums.
- **Legacy Forge (1.7.10, 1.8.9, early 1.12.2)**: Installed older Forge versions directly from the verified installer archive instead of calling `--installClient`, which older Forge installers do not support, and reused already installed legacy Forge profiles.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.6.5...v1.6.6
