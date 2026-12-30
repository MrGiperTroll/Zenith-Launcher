> **Windows download notice**
> The 1.8.6 installer and portable launcher are not signed with Windows Authenticode under a one-time owner exception. Zenith now includes its own project public key for checking future updates. This project signature does not establish a Windows publisher or eliminate security warnings. Stop if antivirus flags a file.

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.6/ZenithLauncher_Setup_v1.8.6.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

If you have 1.8.5 or an older version, download and verify this installer manually once; the old launcher does not contain the new public key. Later updates with valid project-signed metadata are designed to install from the update button. The first real transition from 1.8.6 to a newer published release has not yet occurred. Portable copies remain manual.

Compare the download against [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.6/SHA256SUMS.txt) and see [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). For a portable copy, download [ZenithLauncher_Portable_v1.8.6.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.6/ZenithLauncher_Portable_v1.8.6.zip).

[UpdateManifest.json](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.6/UpdateManifest.json) and [UpdateManifest.sig](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.6/UpdateManifest.sig) are for the independently verified project update metadata. See the [code signing policy](https://github.com/MrGiperTroll/Zenith-Launcher/blob/v1.8.6/docs/CODE_SIGNING.md).

### Launcher updates

- Add verification of project-signed update metadata, while preserving the existing Windows publisher checks. The launcher verifies the signature and exact installer digest before starting an update.
- Reject tampered, expired or mismatched update metadata and keep the final installer locked against changes during verification and startup.

[Full changelog](https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.5...v1.8.6)