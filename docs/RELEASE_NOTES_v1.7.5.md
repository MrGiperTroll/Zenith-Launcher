<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.5/ZenithLauncher_Setup_v1.7.5.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.5/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). Download the [ZenithLauncher_Portable_v1.7.5.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.5/ZenithLauncher_Portable_v1.7.5.zip) for a portable copy.

### Minecraft downloads and multiplayer

- If a download stops, Zenith retries it and can resume when the server supports it. Existing game files stay in place until the replacement passes its checks.
- Older versions can recover missing resource copies and damaged libraries. Zenith also avoids downloading a second Java runtime during installation.
- Offline profiles for Minecraft 1.16.4 and 1.16.5 can use a compatible Mojang library to restore the Multiplayer button. Servers that require an authenticated account still require one.
- The server list now requests player counts using the 1.16.4 and 1.16.5 protocol for those profiles and keeps the address you entered when a server redirects through DNS.

### Crash Doctor 2.7.0

- Offline reports now highlight the likely cause before routine messages. Crash Doctor distinguishes Java heap errors from native memory failures and recognizes full disks, broken archives and missing native libraries.
- Crash Doctor ignores stale logs from earlier sessions and keeps full version numbers when suggesting missing Fabric dependencies.
- If Windows blocks a bundled plugin update, the launcher can still open and retry the update on the next start.

### Profiles, worlds and screenshots

- Simultaneous imports of worlds with the same name get separate folders. Zenith checks for level.dat before adding a world and preserves existing files if extracting a replacement fails.
- The profile editor retries unsaved changes on the next save after a temporary file lock. Plugins receive save notifications only after the launcher writes the settings.
- Screenshot previews are ready when the gallery displays the new entries.

[Full changelog](https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.7.4...v1.7.5)
