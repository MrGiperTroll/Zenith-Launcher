> **Windows download notice**
> The 1.8.2 installer and portable launcher are unsigned. Windows may warn about an unknown publisher. Download only from this release and compare the SHA-256 checksum before opening the file. Stop if antivirus flags a file; checksum verification does not establish malware safety.

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.2/ZenithLauncher_Setup_v1.8.2.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.2/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). For a portable copy, download [ZenithLauncher_Portable_v1.8.2.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.2/ZenithLauncher_Portable_v1.8.2.zip).

[Code signing policy](https://github.com/MrGiperTroll/Zenith-Launcher/blob/v1.8.2/docs/CODE_SIGNING.md)

### Files, accounts and launching

- Preserve folders when a plugin move fails and protect account and configuration backups.
- Open file locations without executing the selected mod. Preserve valid JVM module options on Java 9–11.
- Return account snapshots rather than sharing mutable account state during refresh.
- Require official Fabric and Quilt profile metadata; OptiFine mirror downloads require approval of the exact version and fingerprint.

### Downloads and updates

- Prevent catalog files with conflicting owners from overwriting each other. Recover when registering a downloaded file fails.
- Resume downloads only for the same final resource and strong validator; improve transfer estimates and time out stalled response bodies.
- Keep portable updates manual. Automatic installer execution requires a trusted matching signed publisher; unsigned installations must update manually.

### Verification

- Document reproducible test commands and CI evidence. Add Worker quota, route and upstream error tests. Worker changes require a separate deployment.

[Full changelog](https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.1...v1.8.2)
