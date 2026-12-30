# Security

Zenith Launcher is open source — you can read the code here or build the installer yourself from source.

## Verifying Downloads

Every release from `v1.2.0` onward includes a `SHA256SUMS.txt` file next to the Windows installer.

To check a downloaded file in PowerShell:

```powershell
Get-FileHash .\ZenithLauncher_Setup_vX.Y.Z.exe -Algorithm SHA256
```

Compare the printed hash with the line in `SHA256SUMS.txt` on the same [GitHub Release](https://github.com/MrGiperTroll/Zenith-Launcher/releases). They should match exactly.

A matching checksum identifies the published asset; it is not a malware verdict. GitHub's automatic **Source code (zip)** download is a snapshot of the tagged source, not the portable package or installer. Do not compare it to their checksums.

If antivirus software detects a threat, keep the file blocked. Record the alert name, affected file and download URL for investigation. Do not allow the detection or disable protection to run the file. A threat detection is different from a SmartScreen reputation warning.

## Windows SmartScreen

Windows Defender SmartScreen may show a **"Windows protected your PC"** warning the first time you run the installer.

The 1.8.0, 1.8.1, 1.8.2 and 1.8.3 installers and portable launchers are unsigned. For signed releases, check the publisher as well. See the [Code signing policy](docs/CODE_SIGNING.md). Verify the expected publisher in File Properties → Digital Signatures and compare the file hash against the release checksums. If verification fails, stop.

The update path in the current source requires a registered installation and a matching, valid, timestamped signing certificate on both the launcher and updater. Unsigned bootstrap installations, changed certificates and portable copies require manual installation or replacement after verification; a checksum alone does not prove publisher identity. The release policy and historical unsigned status above are unchanged.

If you'd rather not run prebuilt binaries, you can build Zenith Launcher yourself with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (see [README.md](README.md#for-developers)).

## Privacy & Local Data

- **Accounts:** Microsoft and Ely.by tokens are encrypted on your PC using Windows DPAPI (`ProtectedData`, tied to your Windows user) and saved in `%AppData%\.zenith\accounts.json`.
- **Logs:** Access tokens, UUIDs, emails, IP addresses, and local user paths are stripped from crash reports before optional AI analysis, and access tokens/credentials are omitted from `launcher.log`.
- **Network services & proxy worker:** The launcher connects directly to Mojang/Microsoft, Modrinth, Adoptium, and GitHub Releases over HTTPS. For CurseForge catalog requests and Ely.by OAuth2 token exchange/refresh (`/token`, `/refresh`), the launcher uses a Cloudflare Worker proxy (`cf-curseforge-proxy.elijahsydorenko.workers.dev`) so API keys and the OAuth client secret stay server-side; you can switch CurseForge to direct `api.curseforge.com` with your own API key at any time in **Settings -> Launcher -> Integrations**.
- **Discord Rich Presence** is off by default on new installations. You can opt in during setup or in Settings. Upgrades retain the saved preference. When the Discord desktop app is running, Zenith sends it launcher activity. This can include your profile name, Minecraft version and account type. Visibility depends on Discord settings. Turn off **Discord Rich Presence** in Zenith's system settings to stop sharing. See the [Discord privacy policy](https://discord.com/privacy).
- **Optional AI Crash Doctor:** Cloud AI crash analysis is **disabled by default**. On a crash, nothing is sent until you explicitly enable it in **Settings -> Launcher -> Integrations** or via the one-time prompt inside the Crash Doctor window. When enabled, only a sanitized log tail (capped at 8 KB), mod list (ID/name/version/enabled state), and Minecraft/loader/Java/RAM metadata are sent to `cf-curseforge-proxy.elijahsydorenko.workers.dev/ai/diagnose`.
- **No analytics/tracking:** Zenith Launcher does not collect telemetry, usage metrics, or advertising identifiers.
- **Plugins:** JavaScript (`.js`) and `.NET` (`.dll`) plugins are checked before they can run, and you have to review and approve their requested permissions first.

### Service privacy policies

GitHub receives requests for update checks. Content searches and downloads send queries, version identifiers and connection data to the selected provider. Account services receive authentication requests. Optional integrations have their own controls above.

- [GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement), [Microsoft and Mojang](https://privacy.microsoft.com/privacystatement), [Adoptium / Eclipse](https://www.eclipse.org/legal/privacy.php)
- [Modrinth](https://modrinth.com/legal/privacy), [CurseForge / Overwolf](https://legal.overwolf.com/docs/overwolf/platform/platform-privacy-policy), [Cloudflare](https://www.cloudflare.com/privacypolicy/), [Discord](https://discord.com/privacy)

For Ely.by, review the terms presented by [the account service](https://account.ely.by/) before linking an account. The launcher cannot delete data held by external services. To remove local data, close Zenith and back up your worlds and profiles before removing the data folder.

## Supported Versions

Only the latest release receives security fixes.

| Version | Supported |
| --- | --- |
| Latest (`1.6.x`) | Yes |
| Older releases (`< 1.6.x`) | No |

## Reporting a Security Issue

Please **don't** open a public issue for security bugs.

Report them privately through [GitHub Security Advisories](https://github.com/MrGiperTroll/Zenith-Launcher/security/advisories/new) with:
- A short description of the issue and its impact
- Steps to reproduce it
- Which version of Zenith Launcher is affected
