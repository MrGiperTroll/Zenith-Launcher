<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="docs/assets/hero-banner.png" width="100%" alt="Zenith Launcher — Modpacks, plugins &amp; live themes built native for Windows"/></a>
</p>

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="docs/assets/download-windows.svg" width="35.5%" alt="Download for Windows"/></a>
  <a href="PLUGINS_AI_GUIDE.md"><img src="docs/assets/card-plugins.svg" width="31.5%" alt="JS and .NET Plugins"/></a>
  <a href="SECURITY.md"><img src="docs/assets/card-security.svg" width="31.5%" alt="Verified and Private"/></a>
</p>

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="https://img.shields.io/github/v/release/MrGiperTroll/Zenith-Launcher?label=release&color=7C3AED" alt="Latest Release"/></a>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases"><img src="https://img.shields.io/github/downloads/MrGiperTroll/Zenith-Launcher/total?label=downloads&color=6D28D9" alt="Total Downloads"/></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-282B40?logo=windows&logoColor=white" alt="Windows 10/11 x64"/>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white" alt=".NET 10"/>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/MrGiperTroll/Zenith-Launcher?color=282B40" alt="MIT License"/></a>
  <img src="https://img.shields.io/badge/languages-6-7C3AED" alt="6 Languages"/>
</p>

<p>
  <img src="docs/assets/trust-bento.svg" width="100%" alt="100% Open Source MIT, Local DPAPI Accounts, Verifiable SHA-256 Releases, 233 Automated Tests"/>
</p>

## Interface

| Profiles &amp; Groups | Unified Catalog (Modrinth + CurseForge) |
| :---: | :---: |
| <img src="docs/assets/screenshot-profiles.png" alt="Profiles and Groups"/> | <img src="docs/assets/screenshot-catalog.png" alt="Unified Modrinth and CurseForge Catalog"/> |
| **Crash Doctor &amp; Plugin System** | **Live Themes &amp; Appearance** |
| <img src="docs/assets/screenshot-plugins.png" alt="Crash Doctor and Plugin System"/> | <img src="docs/assets/screenshot-themes.png" alt="Live Themes and Appearance"/> |

## Key Features

| Area | What it does |
| --- | --- |
| **Unified Catalog** | Search and install mods, modpacks, resource packs, shaders, and world-scoped datapacks from **Modrinth** and **CurseForge** in one view — globally or targeted directly at any profile, with recursive dependency resolution and resumable downloads. |
| **1-Click Content Updates** | Check and update installed mods, resource packs, shaders, and datapacks inside any profile with journaled rollback on failure. |
| **Version Migration** | Switch a profile's Minecraft version and mod loader in place or as a cloned copy (**Create as new profile**), backed by mod compatibility auditing and automatic rollback. |
| **Profile Storage &amp; Import** | Organize profiles as **Separate**, **Family**, or **Shared** game directories. Import from MultiMC, Prism Launcher, Modrinth, CurseForge, or existing folders, and export clean ZIP archives. |
| **Crash Doctor &amp; Plugins** | Extend the launcher with sandboxed JavaScript (`Jint`) or collectible `.NET` (`.dll`) plugins featuring capability permissions, passive AST/PE inspection before trust, UI slots, and declarative modals. Ships with **Crash Doctor** for live log diagnostics and dependency auto-fix. |
| **Live Themes &amp; Effects** | Switch themes, accents, fonts, and UI scale live without restarting, plus optional interactive weather and particle physics. |
| **Loaders, Java &amp; Accounts** | Automatic **Fabric**, **Forge**, **NeoForge**, **Quilt**, and **OptiFine** setup; managed Adoptium/Temurin **Java 8–25** without overriding custom Java paths; **Microsoft**, **Ely.by**, and **Offline** accounts encrypted via Windows DPAPI; client `servers.dat` manager; **Discord Rich Presence**. |
| **6 Languages** | Instant runtime switching across **English**, **Українська**, **Русский**, **Türkçe**, **Deutsch**, and **Français**. |

## Install &amp; Verify

1. Download `ZenithLauncher_Setup_vX.Y.Z.exe` from [GitHub Releases](https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest).
2. *(Optional)* Verify its SHA-256 checksum against `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\ZenithLauncher_Setup_vX.Y.Z.exe -Algorithm SHA256
   ```
3. Run the installer — it installs per-user without admin privileges and checks for updates automatically.

<details>
<summary><strong>Windows SmartScreen prompt ("Windows protected your PC")</strong></summary>

Zenith Launcher is an independent open-source project and its `.exe` installer is currently unsigned (no paid commercial Authenticode certificate). Make sure you downloaded it from `https://github.com/MrGiperTroll/Zenith-Launcher/releases`, verify the SHA-256 checksum, then click **More info** -> **Run anyway**. See [SECURITY.md](SECURITY.md) for details.
</details>

## Build from Source

Requires **Windows 10/11 (x64)**, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and optionally [Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer.

```powershell
git clone https://github.com/MrGiperTroll/Zenith-Launcher.git
cd Zenith-Launcher

# Build Debug / Release (0 warnings, 0 errors)
dotnet build ZenithLauncher.csproj -c Debug
dotnet build ZenithLauncher.csproj -c Release

# Run automated tests (if ZenithLauncher.Tests is checked out alongside)
dotnet test ..\ZenithLauncher.Tests\ZenithLauncher.Tests.csproj

# Build the Windows installer
powershell -ExecutionPolicy Bypass -File installer\Build-Installer.ps1
```

## Documentation &amp; Links

| Document | Description |
| --- | --- |
| [ARCHITECTURE.md](ARCHITECTURE.md) | Subsystem map, entry points, storage layout, and core data flows |
| [PLUGINS_AI_GUIDE.md](PLUGINS_AI_GUIDE.md) | Complete guide and API reference for JS and .NET plugins |
| [SECURITY.md](SECURITY.md) | SHA-256 verification, SmartScreen FAQ, privacy, and vulnerability reporting |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Development setup, commit conventions, and pull request guidelines |
| [CHANGELOG.md](CHANGELOG.md) | Full release history (Keep a Changelog) |
| [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) | Community standards |

Licensed under the [MIT License](LICENSE). Built with [Avalonia UI](https://avaloniaui.net/), [CmlLib.Core](https://github.com/CmlLib/CmlLib.Core), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [Jint](https://github.com/sebastienros/jint), and [DiscordRichPresence](https://github.com/Lachee/discord-rpc-csharp).
