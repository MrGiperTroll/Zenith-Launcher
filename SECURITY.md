# Security

Zenith Launcher is open source — you can read the code here or build the installer yourself from source.

## Verifying Downloads

Every release from `v1.2.0` onward includes a `SHA256SUMS.txt` file next to the Windows installer.

To check a downloaded file in PowerShell:

```powershell
Get-FileHash .\ZenithLauncher_Setup_vX.Y.Z.exe -Algorithm SHA256
```

Compare the printed hash with the line in `SHA256SUMS.txt` on the same [GitHub Release](https://github.com/MrGiperTroll/Zenith-Launcher/releases). They should match exactly.

## Windows SmartScreen

Windows Defender SmartScreen may show a **"Windows protected your PC"** warning the first time you run the installer.

Code-signing certificates cost money every year, so as an independent open-source project our `.exe` installers are currently unsigned. SmartScreen warns about any new unsigned installer until enough people download it.

What to do:
1. Download the installer only from [GitHub Releases](https://github.com/MrGiperTroll/Zenith-Launcher/releases).
2. *(Optional)* Check its SHA-256 hash against `SHA256SUMS.txt`.
3. Click **More info** -> **Run anyway**.

If you'd rather not run prebuilt binaries, you can build Zenith Launcher yourself with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (see [README.md](README.md#for-developers)).

## Privacy & Local Data

- **Accounts:** Microsoft and Ely.by tokens are encrypted on your PC using Windows DPAPI (`ProtectedData`, tied to your Windows user) and saved in `%AppData%\.zenith\accounts.json`.
- **Logs:** Access tokens and credentials are stripped from `launcher.log` and crash output.
- **No telemetry:** There is no analytics or tracking. The launcher only connects to Mojang/Microsoft, Ely.by, Modrinth, CurseForge, Adoptium, and GitHub Releases over HTTPS.
- **Plugins:** JavaScript (`.js`) and `.NET` (`.dll`) plugins are checked before they can run, and you have to review and approve their requested permissions first.

## Supported Versions

Only the latest release receives security fixes.

| Version | Supported |
| --- | --- |
| Latest (`1.3.x`) | Yes |
| Older releases (`< 1.3.x`) | No |

## Reporting a Security Issue

Please **don't** open a public issue for security bugs.

Report them privately through [GitHub Security Advisories](https://github.com/MrGiperTroll/Zenith-Launcher/security/advisories/new) with:
- A short description of the issue and its impact
- Steps to reproduce it
- Which version of Zenith Launcher is affected
