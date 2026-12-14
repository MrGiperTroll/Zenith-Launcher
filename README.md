<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="docs/assets/hero-banner.png" width="100%" alt="Zenith Launcher — A fast, lightweight Minecraft launcher for Windows"/></a>
</p>

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="https://img.shields.io/github/v/release/MrGiperTroll/Zenith-Launcher?label=release&color=8B5CF6&labelColor=16171A" alt="Latest Release"/></a>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases"><img src="https://img.shields.io/github/downloads/MrGiperTroll/Zenith-Launcher/total?label=downloads&color=2C2F3E&labelColor=16171A" alt="Total Downloads"/></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-2C2F3E?labelColor=16171A" alt="Windows 10/11 x64"/>
  <img src="https://img.shields.io/badge/.NET-10.0-2C2F3E?labelColor=16171A" alt=".NET 10"/>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/MrGiperTroll/Zenith-Launcher?color=2C2F3E&labelColor=16171A" alt="MIT License"/></a>
  <img src="https://img.shields.io/badge/languages-6-2C2F3E?labelColor=16171A" alt="6 Languages"/>
</p>

## Interface

| Profiles &amp; Groups | Catalog |
| :---: | :---: |
| <img src="docs/assets/screenshot-profiles.png" alt="Profiles and Groups"/> | <img src="docs/assets/screenshot-catalog.png" alt="Modrinth and CurseForge Catalog"/> |
| **Plugin System** | **Appearance** |
| <img src="docs/assets/screenshot-plugins.png" alt="Plugin System"/> | <img src="docs/assets/screenshot-themes.png" alt="Appearance"/> |

## Install

<details>
<summary>Windows: .exe installer</summary>

1. Download the latest `ZenithLauncher_Setup_*.exe` from [GitHub Releases](https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest).
2. Run the installer — it installs per-user without admin privileges.
3. Updates are checked automatically inside the launcher.

</details>

## FAQ

<details>
<summary>Is it free and open source?</summary>

Yes. Zenith Launcher is completely free, has no ads or paywalls, and is released under the [MIT License](LICENSE).

</details>

<details>
<summary>Do I need to install Java?</summary>

No. Zenith downloads and manages the right Adoptium/Temurin Java runtime (Java 8–25) for each Minecraft version automatically. If you prefer your own Java build, you can still point any profile to a custom path.

</details>

<details>
<summary>Windows SmartScreen shows a warning</summary>

The installer isn't signed with a paid commercial certificate yet, so Windows SmartScreen may show a warning on first run. If you downloaded it directly from [GitHub Releases](https://github.com/MrGiperTroll/Zenith-Launcher/releases), click **More info** -> **Run anyway**. Checksum verification instructions are in [SECURITY.md](SECURITY.md).

</details>

<details>
<summary>Can I import my existing profiles?</summary>

Yes. You can import modpacks and instances from MultiMC, Prism Launcher, Modrinth, CurseForge, or any existing Minecraft folder, and export profiles back to clean ZIP archives.

</details>

<details>
<summary>What accounts and mod loaders are supported?</summary>

Zenith supports **Microsoft**, **Ely.by**, and **Offline** accounts (tokens stay encrypted locally via Windows DPAPI), along with **Vanilla**, **Fabric**, **Forge**, **NeoForge**, **Quilt**, and **OptiFine**. You can also browse and update mods, modpacks, shaders, resource packs, and datapacks from Modrinth and CurseForge.

</details>

<details>
<summary>Does it collect any telemetry?</summary>

No. There is no analytics, tracking, or telemetry of any kind. The launcher only talks to the game and content services you use (Mojang/Microsoft, Modrinth, CurseForge, Adoptium, and GitHub for update checks).

</details>

## For developers

Built with **.NET 10** and **Avalonia UI**, licensed under [MIT](LICENSE).  
[Architecture](ARCHITECTURE.md) · [Plugin Guide](PLUGINS_AI_GUIDE.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md)

<details>
<summary>How to build from source</summary>

Requires **Windows 10/11 (x64)**, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and optionally [Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer.

```powershell
git clone https://github.com/MrGiperTroll/Zenith-Launcher.git
cd Zenith-Launcher

# Build Debug / Release
dotnet build ZenithLauncher.csproj -c Debug
dotnet build ZenithLauncher.csproj -c Release

# Run tests (if ZenithLauncher.Tests is checked out alongside)
dotnet test ..\ZenithLauncher.Tests\ZenithLauncher.Tests.csproj

# Build the Windows installer
powershell -ExecutionPolicy Bypass -File installer\Build-Installer.ps1
```

</details>

---

<sub>NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.</sub>
