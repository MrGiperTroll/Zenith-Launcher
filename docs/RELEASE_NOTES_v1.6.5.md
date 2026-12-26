<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.5/ZenithLauncher_Setup_v1.6.5.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.5/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md).

### Security & Sign-In

- **Ely.by sign-in**: Removed the embedded app secret from the launcher—token exchange and refresh now run through the backend proxy, which also accepts longer Ely.by authorization codes and refresh tokens. Missing or invalid UUIDs are rejected instead of falling back to a random ID.
- **Microsoft sign-in**: Added PKCE (`S256`) protection, stronger random `state` values, duplicate query parameter checks, and cleaner local listener shutdown.
- **Consistent offline player IDs**: Offline accounts now keep the same standard Minecraft UUID (derived from your username) in both the launcher and the game instead of getting a new random UUID on each launch.

### Fixes & Cleanup

- Enforced size limits when reading unpacked resource pack, datapack, and world icon files.
- Reused a shared HTTP client for optional AI crash diagnostics and removed an unused Forge installer package.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.6.4...v1.6.5
