# Security & Integrity

Zenith Launcher is 100% open source. You can inspect every line of code in this repository or compile the installer yourself from source.

## Verifying Downloads (SHA-256)

Every release from `v1.2.0` onward ships with a `SHA256SUMS.txt` file alongside the Windows installer.

To verify a downloaded installer in PowerShell:

```powershell
Get-FileHash .\ZenithLauncher_Setup_vX.Y.Z.exe -Algorithm SHA256
```

Compare the printed `Hash` value with the corresponding entry in `SHA256SUMS.txt` attached to the same [GitHub Release](https://github.com/MrGiperTroll/Zenith-Launcher/releases). The two hashes must match character for character.

## Windows SmartScreen Warning

When you run the Zenith Launcher installer on Windows, Microsoft Defender SmartScreen may display a **"Windows protected your PC"** prompt.

**Why this happens:** Commercial Authenticode code-signing certificates require an annual paid subscription from a Certificate Authority. As an independent, non-commercial open-source project, Zenith Launcher installers are currently unsigned. SmartScreen flags any newly published unsigned `.exe` until it builds download reputation.

**What to do:**
1. Download Zenith Launcher **only** from the official [GitHub Releases](https://github.com/MrGiperTroll/Zenith-Launcher/releases) page.
2. Verify the file's SHA-256 checksum against `SHA256SUMS.txt`.
3. In the SmartScreen window, click **More info**, then **Run anyway**.

If you prefer not to run prebuilt binaries, you can build the launcher directly from source using the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (see [README.md](README.md#building-from-source)).

## Privacy & Local Data Security

- **Credential encryption:** Microsoft and Ely.by OAuth tokens are encrypted at rest using Windows DPAPI (`ProtectedData`, scoped to the current Windows user) and stored locally in `%AppData%\.zenith\accounts.json`.
- **Log redaction:** Access tokens and sensitive credentials are redacted from `launcher.log` and crash output.
- **No telemetry:** Zenith Launcher contains no analytics, tracking, or phone-home code. All network requests go directly to official game, mod, and runtime APIs (Mojang/Microsoft, Ely.by, Modrinth, CurseForge, Adoptium, GitHub Releases) over HTTPS.
- **Plugin trust model:** JavaScript (`.js`) and .NET (`.dll`) plugins are scanned passively via AST / PE metadata before execution. Users must explicitly review requested capabilities and approve trust before a plugin runs.

## Supported Versions

Security fixes are provided for the latest stable release only.

| Version | Supported |
| --- | --- |
| Latest (`1.1.x`) | Yes |
| Older releases (`< 1.1.x`) | No |

## Reporting a Vulnerability

Please **do not** open a public GitHub issue for security vulnerabilities.

Instead, report them privately using [GitHub Security Advisories](https://github.com/MrGiperTroll/Zenith-Launcher/security/advisories/new) so we can investigate, prepare a fix, and coordinate disclosure responsibly.

Please include:
- A clear description of the vulnerability and its potential impact.
- Steps to reproduce or a minimal proof of concept.
- Affected Zenith Launcher version(s).

We aim to acknowledge reports within 72 hours and provide a fix or mitigation plan as quickly as possible.
