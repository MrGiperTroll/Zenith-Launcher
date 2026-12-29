> **Windows download notice**
> The 1.8.1 installer and portable launcher are unsigned. Windows may warn about an unknown publisher. Download only from this release and compare the SHA-256 checksum before opening the file.

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.1/ZenithLauncher_Setup_v1.8.1.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.1/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). For a portable copy, download [ZenithLauncher_Portable_v1.8.1.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.1/ZenithLauncher_Portable_v1.8.1.zip).

[Code signing policy](https://github.com/MrGiperTroll/Zenith-Launcher/blob/v1.8.1/docs/CODE_SIGNING.md)

### Modpacks and profiles

- Recover interrupted modpack updates when Zenith starts again, rather than leaving a partially updated profile.
- Keep manually installed mods and configuration files from being silently replaced by conflicting pack files. Reject unreadable pack tracking data before an update.
- Compare prerelease versions correctly and report catalog failures instead of incorrectly saying a pack is current.
- Validate installed dependencies before reporting successful updates, and clean up failed world downloads.
- Reject imports with an unknown Minecraft version rather than assigning a guessed version. Keep profile operations coordinated while cloning.

### Launching and repairs

- Reuse prepared Fabric profiles when the version service cannot be reached, including server errors.
- Check local Ely.by launch requirements during offline preparation.
- Detect and repair damaged native libraries and archives, even when their directory metadata still looks valid.
- Stop a pending launch if its selected account was removed. Keep Discord activity tied to a running game when another game exits.
- Retry log writes and recover profile metadata after temporary file locks.

### Catalog, plugins and interface

- Keep catalog filters and sorting consistent as results arrive. Distinguish incomplete results from a successful search.
- Isolate inaccessible plugin files during discovery and allow pending managed plugin callbacks to finish before unloading.
- Crash Doctor now includes Spanish, Polish and Brazilian Portuguese messages, handles literal characters in mod names and includes fixes to bundled plugin handling.
- Use the keyboard to expand settings and open screenshots.

[Full changelog](https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.0...v1.8.1)
