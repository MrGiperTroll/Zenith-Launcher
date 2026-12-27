<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.10/ZenithLauncher_Setup_v1.6.10.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.10/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md).

### Fixed

- **Ely.by and Offline skins & avatars**: Fixed Ely.by skin loading failing when Ely.by returns plain `http://` links or redirects, separated cached avatars between Microsoft, Ely.by, and Offline accounts that share the same username, cleaned up corrupted cached avatars automatically, added a backup source when `mc-heads.net` is unavailable, and showed an error message instead of leaving the skin preview blank when loading fails. Importing a skin by username while viewing an Ely.by account now checks Ely.by first.
- **Ely.by skins in-game on Minecraft 26.x / Java 25**: Automatically updates `authlib-injector` to a current compatible release (1.2.8+) when launching with an Ely.by account, while falling back to the existing copy if you are offline or another game window has it open.
- **Custom theme Apply button hover**: Fixed the **Apply** button in the custom theme color picker turning transparent when hovered over.

### Other

- Updated publisher and copyright metadata in the launcher, license, and installer to **MrGiperTroll**.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.6.9...v1.6.10
