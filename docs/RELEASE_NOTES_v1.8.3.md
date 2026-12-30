> **Windows download notice**
> The 1.8.3 installer and portable launcher are unsigned. Windows may warn about an unknown publisher. Download only from this release and compare the SHA-256 checksum before opening the file. Stop if antivirus flags a file; checksum verification does not establish malware safety.

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.3/ZenithLauncher_Setup_v1.8.3.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.3/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). For a portable copy, download [ZenithLauncher_Portable_v1.8.3.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.3/ZenithLauncher_Portable_v1.8.3.zip).

[Code signing policy](https://github.com/MrGiperTroll/Zenith-Launcher/blob/v1.8.3/docs/CODE_SIGNING.md)

### Catalog and profiles

- Preserve the selected catalog version when adding datapacks to a world, even when the version is outside the initial list.
- Keep selected game versions and loader filters consistent when opening details or installing a modpack. Avoid falling back to an incompatible download or silently changing catalog source.
- Reject Modrinth manifests with missing game versions or conflicting loaders instead of guessing.
- Keep profile settings when cloning, without reusing the source profile's runtime identity. Ignore stale version and loader responses and prevent launch without a selected profile.

### Interface and files

- Prevent toggling a file from overwriting another file with the target name.
- Reject ambiguous or invalid world archives; accept a single world inside wrapper directories.
- Search by display title or filename and match translated settings labels without hiding their parent sections.
- Cancel superseded author requests and limit thumbnail loading to avoid stale cards.

### Development

- Consolidate catalog card mapping and keep author service data independent of view models.
- Update the project rules and verification guide to identify the actual test entry points and supported signing policy.

[Full changelog](https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.2...v1.8.3)
