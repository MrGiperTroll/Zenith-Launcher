> **Windows download notice**
> The 1.8.4 installer and portable launcher are unsigned under a one-time owner exception. SignPath enrollment is pending; later Windows releases require verified signatures. Windows may warn about an unknown publisher. Download only from this release and compare the SHA-256 checksum before opening the file. Stop if antivirus flags a file; checksum verification does not establish malware safety.

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.4/ZenithLauncher_Setup_v1.8.4.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.4/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). For a portable copy, download [ZenithLauncher_Portable_v1.8.4.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.4/ZenithLauncher_Portable_v1.8.4.zip).

[Code signing policy](https://github.com/MrGiperTroll/Zenith-Launcher/blob/v1.8.4/docs/CODE_SIGNING.md)

### Downloads, accounts and plugins

- Bound account, catalog and update metadata requests in size and time. Keep OAuth error messages limited and do not cache token responses in the Worker.
- Apply JVM argument permissions consistently and settle cancelled plugin dialogs.
- Limit plugin HTTP request duration, redirect handling and download stalls, preserving existing files on failure.
- Write update-helper diagnostics to the selected launcher data directory.

### Interface and maintenance

- Make theme-save cancellation and scheduling more dependable, and route clipboard commands through a testable desktop service.
- Crash Doctor now runs locally only. Remove AI settings, cloud requests and built-in AI analysis; retain local crash diagnostics. The retired cloud routes are also removed from the Worker source but require a separate deployment.
- Clarify privacy, release verification, plugin trust and signing requirements. Signing enrollment is still pending.

Worker changes require a separate deployment.

**Deployment follow-up (2026-12-30, about 10:16 UTC):** Production Worker version `423652c5-782d-49dc-b208-bf10031baf38` returned HTTP 404 for GET requests to both retired routes (`/ai/status` and `/ai/diagnose`). The health and CurseForge probes returned 200, and a malformed OAuth request still returned 400. No live account sign-in was tested.

[Full changelog](https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.3...v1.8.4)
