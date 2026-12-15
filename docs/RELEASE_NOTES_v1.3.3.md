<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.3/ZenithLauncher_Setup_v1.3.3.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.3/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md).

### First run, display scaling & crash diagnostics

- The main window now adapts to your screen working area and 125–175% Windows DPI scaling so the bottom Play bar stays visible above the taskbar on laptops and high-DPI monitors.
- Clicking **Play** without an account now takes you straight to the Accounts screen to sign in with Microsoft, Ely.by, or create an offline profile instead of silently creating `Steve`.
- Built-in **Crash Doctor** is now enabled by default for new installations to diagnose Minecraft crashes right away.
- If the launcher encounters a fatal error during startup, it now displays a Windows dialog pointing to `crash.log` instead of closing silently.

### Accounts & sign-in

- Microsoft and Ely.by sign-in now show the real error message when something goes wrong (instead of a generic error type) and give you up to 5 minutes to complete browser sign-in.
- Closing your browser during sign-in is detected reliably again, and closing the browser tab right after sign-in finishes no longer cancels token exchange.
- Ely.by sign-in now starts listening for the browser callback before opening the browser and ignores stray browser requests instead of failing the login.

### Security, stability & catalog

- Built-in updater downloads now verify the installer's SHA-256 hash before running it.
- Fixed Crash Doctor memory limits during long game sessions, tightened plugin file-access and Java permission checks, and prevented plugin network calls from freezing the interface.
- Fixed edge cases when loading catalog versions, handling broken modpack archives, reading multiplayer `servers.dat` files, and navigating between profile tabs and the server list.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.3.2...v1.3.3
