<p align="center">
  <img src="docs/assets/zenith-logo.svg" width="96" height="96" alt="Zenith Launcher Logo"/>
</p>

<h1 align="center">Zenith Launcher</h1>

<p align="center">
  A fast, open-source Minecraft launcher for Windows built with .NET 10 &amp; Avalonia UI.<br/>
  Unified Modrinth + CurseForge catalog, 1-click updates, version migration, live themes, and a full JS/C# plugin system.
</p>

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest">
    <img src="https://img.shields.io/github/v/release/MrGiperTroll/Zenith-Launcher?label=release&color=8B5CF6" alt="Latest Release"/>
  </a>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases">
    <img src="https://img.shields.io/github/downloads/MrGiperTroll/Zenith-Launcher/total?label=downloads&color=6D28D9" alt="Total Downloads"/>
  </a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-2E3139?logo=windows&logoColor=white" alt="Platform Windows 10/11 x64"/>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white" alt=".NET 10"/>
  <a href="LICENSE">
    <img src="https://img.shields.io/github/license/MrGiperTroll/Zenith-Launcher?color=2E3139" alt="License MIT"/>
  </a>
  <img src="https://img.shields.io/badge/languages-6-8B5CF6" alt="6 Languages"/>
</p>

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest">
    <img src="docs/assets/download-windows.svg" width="320" alt="Download Zenith Launcher for Windows"/>
  </a>
</p>

<p align="center">
  <sub>
    100% open source · No telemetry · <a href="SECURITY.md">Verify SHA-256 &amp; SmartScreen FAQ</a> · <a href="CHANGELOG.md">Changelog</a>
  </sub>
</p>

## Screenshots

> _Fresh UI screenshots are being prepared in `docs/assets/`. Run the launcher locally or check the latest release to explore the interface._

<!--
<p align="center">
  <img src="docs/assets/screenshot-profiles.png" alt="Profiles & Launch Bar"/>
</p>

| Unified Catalog | Profile Editor & 1-Click Updates |
| :---: | :---: |
| <img src="docs/assets/screenshot-catalog.png" alt="Unified Modrinth and CurseForge Catalog"/> | <img src="docs/assets/screenshot-instance.png" alt="Instance Editor and Updates"/> |
| **Crash Doctor & Plugins** | **Live Themes & Appearance** |
| <img src="docs/assets/screenshot-plugins.png" alt="Crash Doctor and Plugin System"/> | <img src="docs/assets/screenshot-themes.png" alt="Live Themes and Customization"/> |
-->

## Features

- **Unified Modrinth + CurseForge Catalog** — Search, browse, and install mods, modpacks, resource packs, shader packs, and world-scoped datapacks from both providers in one place. Supports global browsing and profile-targeted installs with strict version/loader matching, recursive required-dependency resolution, and resumable downloads.
- **1-Click Content Updates** — Check and update installed mods, resource packs, shaders, and datapacks directly inside any profile with journaled rollback if an update fails.
- **In-Place & Clone Version Migration** — Upgrade or switch a profile's Minecraft version and mod loader in place or as a cloned profile ("Create as new profile"), backed by mod compatibility auditing and automatic rollback on failure.
- **Flexible Profile Storage Modes** — Organize instances as **Separate** (`instances/`), **Family** (`families/`), or **Shared** (`shared_game/`) folders. Import packs from MultiMC, Prism Launcher, Modrinth, CurseForge, or existing folders, and export profiles as clean ZIP archives.
- **Crash Doctor & JS/C# Plugin System** — Extend the launcher with sandboxed JavaScript (`Jint`) or collectible `.NET` (`.dll`) plugins featuring capability permissions, passive AST/PE inspection before trust approval, UI slots, and declarative modals. Ships with the bundled **Crash Doctor** plugin for live game log diagnostics and automated dependency fixes.
- **Live Themes & Ambient Effects** — Switch themes, accent colors, fonts, and UI scale at runtime without restarting, with optional interactive weather and particle physics.
- **6 Languages** — Built-in localization for **English**, **Українська**, **Русский**, **Türkçe**, **Deutsch**, and **Français** with instant runtime switching.
- **Multi-Account Authentication** — Sign in with **Microsoft** (OAuth2), **Ely.by**, or **Offline** accounts. Tokens are encrypted at rest with Windows DPAPI and redacted from all logs.
- **Mod Loaders, Java & Multiplayer** — Automatic installation for **Fabric**, **Forge**, **NeoForge**, **Quilt**, and **OptiFine**; managed Adoptium/Temurin **Java 8–25** runtimes without overriding custom user Java paths; client `servers.dat` manager with live server ping; and **Discord Rich Presence**.

## Installation

1. Download the latest Windows installer from [GitHub Releases](https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest).
2. *(Optional)* Verify its SHA-256 checksum against `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\ZenithLauncher-Setup-X.Y.Z.exe -Algorithm SHA256
   ```
3. Run the installer. It installs per-user without requiring administrator privileges and checks for updates automatically.

<details>
<summary><strong>Seeing a "Windows protected your PC" SmartScreen prompt?</strong></summary>

Zenith Launcher is an independent open-source project and its `.exe` installer is not signed with a paid commercial Authenticode certificate. Because of this, Windows SmartScreen may warn on newly published releases.

To proceed safely:
1. Make sure you downloaded the file from `https://github.com/MrGiperTroll/Zenith-Launcher/releases`.
2. Click **More info** -> **Run anyway**.

See [SECURITY.md](SECURITY.md) for full verification details and privacy guarantees.
</details>

## Building from Source

### Requirements

- **OS:** Windows 10 or Windows 11 (x64)
- **SDK:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- **Installer (optional):** [Inno Setup 6](https://jrsoftware.org/isinfo.php)

### Build & Test

```powershell
# Clone the repository
git clone https://github.com/MrGiperTroll/Zenith-Launcher.git
cd Zenith-Launcher

# Build Debug or Release (0 warnings, 0 errors)
dotnet build ZenithLauncher.csproj -c Debug
dotnet build ZenithLauncher.csproj -c Release

# Run the launcher
dotnet run --project ZenithLauncher.csproj -c Release

# Run the automated test suite (if ZenithLauncher.Tests is checked out alongside)
dotnet test ..\ZenithLauncher.Tests\ZenithLauncher.Tests.csproj

# Build the Windows Inno Setup installer
powershell -ExecutionPolicy Bypass -File installer\Build-Installer.ps1
```

## Documentation

| Document | Description |
| --- | --- |
| [ARCHITECTURE.md](ARCHITECTURE.md) | Subsystem map, entry points, storage layout, and core data flows |
| [PLUGINS_AI_GUIDE.md](PLUGINS_AI_GUIDE.md) | Complete guide and API reference for JS and .NET plugins |
| [SECURITY.md](SECURITY.md) | SHA-256 verification, SmartScreen FAQ, privacy, and vulnerability reporting |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Development setup, commit conventions, and pull request guidelines |
| [CHANGELOG.md](CHANGELOG.md) | Version history and release highlights |
| [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) | Community standards and behavior expectations |

## License

Zenith Launcher is open-source software licensed under the [MIT License](LICENSE).

## Acknowledgments

- [Avalonia UI](https://avaloniaui.net/) — Cross-platform .NET UI framework
- [CmlLib.Core](https://github.com/CmlLib/CmlLib.Core) — Minecraft launcher core library
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) — Modern MVVM toolkit
- [Jint](https://github.com/sebastienros/jint) — JavaScript interpreter for .NET
- [DiscordRichPresence](https://github.com/Lachee/discord-rpc-csharp) — Discord Rich Presence integration
- [Modrinth](https://modrinth.com/) & [CurseForge](https://www.curseforge.com/) — Mod and modpack ecosystems
