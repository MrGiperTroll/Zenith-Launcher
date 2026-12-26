<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.8/ZenithLauncher_Setup_v1.6.8.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.8/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md).

### What's New

- **One-time OptiFine mirror notice**: The first time you install an OptiFine version that is not already on your PC, the launcher now asks for confirmation before running the patcher from BMCLAPI (since the mirror does not publish an official SHA-256 checksum) and remembers your answer.
- **SRV & legacy server pings**: The server list now looks up `_minecraft._tcp` DNS SRV records on Windows when a domain has no port, and falls back to the legacy `0xFE 0x01` ping format for older Minecraft servers (1.6 and earlier).

### Fixed

- **JS plugin stability**: Kept the script engine locked during synchronous `api.http.get` / `postJson` requests so other events cannot run against the same JavaScript engine at the same time.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.6.7...v1.6.8
