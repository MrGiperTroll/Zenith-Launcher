<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="docs/assets/hero-banner.png" width="100%" alt="Zenith Launcher for Minecraft on Windows"/></a>
</p>

Import your Minecraft profiles from Prism Launcher or MultiMC, or start with a fresh installation. Browse Modrinth and CurseForge together and choose which profile gets each mod.

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

<p align="center">
  <sub>Unsigned open-source installer — if Windows SmartScreen warns on first run, click <strong>More info → Run anyway</strong> or verify the file with <a href="SECURITY.md">SHA256SUMS.txt</a>.</sub>
</p>

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="https://img.shields.io/github/v/release/MrGiperTroll/Zenith-Launcher?label=release&color=8B5CF6&labelColor=16171A" alt="Latest Release"/></a>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases"><img src="https://img.shields.io/github/downloads/MrGiperTroll/Zenith-Launcher/total?label=downloads&color=2C2F3E&labelColor=16171A" alt="Total Downloads"/></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-2C2F3E?labelColor=16171A" alt="Windows 10/11 x64"/>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/MrGiperTroll/Zenith-Launcher?color=2C2F3E&labelColor=16171A" alt="MIT License"/></a>
  <img src="https://img.shields.io/badge/languages-10-2C2F3E?labelColor=16171A" alt="10 Languages"/>
</p>

## Get started on Windows 10 or 11 (x64)

1. Open the [latest release (`v1.7.0`)](https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest). Under **Assets**, download `ZenithLauncher_Setup_v1.7.0.exe`. You can [verify the download](SECURITY.md) with `SHA256SUMS.txt`.
2. Run the installer. It installs for your Windows account without administrator rights.
3. In **Profiles**, choose **Create Profile** to pick a Minecraft version or **Import** to open an existing folder, `.mrpack` or `.zip` file.

Zenith checks for updates automatically and downloads the Java version your profile needs.

## Screenshots

| Profiles &amp; Groups | Catalog |
| :---: | :---: |
| [![Profiles grouped by Minecraft setup](docs/assets/screenshot-profiles.png)](docs/assets/screenshot-profiles.png) | [![Modrinth and CurseForge results with version and loader filters](docs/assets/screenshot-catalog.png)](docs/assets/screenshot-catalog.png) |
| **Plugins** | **Appearance** |
| [![Plugin settings with Crash Doctor](docs/assets/screenshot-plugins.png)](docs/assets/screenshot-plugins.png) | [![Accent colors, language and interface scale](docs/assets/screenshot-themes.png)](docs/assets/screenshot-themes.png) |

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

The installer is unsigned, so Windows SmartScreen may show a warning on first run. [Check the installer’s SHA-256 hash](SECURITY.md) against `SHA256SUMS.txt` from the same [release](https://github.com/MrGiperTroll/Zenith-Launcher/releases).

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
<summary>Can I add more sources to the catalog?</summary>

Yes. With a plugin that adds a catalog source, you can search it alongside Modrinth and CurseForge or pick it in the source filter. Manage your plugins in **Settings → Plugins**.

</details>

<details>
<summary>Does it collect any telemetry?</summary>

No. There is no analytics, tracking, or telemetry of any kind. The launcher only talks to the game and content services you use (Mojang/Microsoft, Modrinth, CurseForge, Adoptium, and GitHub for update checks).

</details>

## For developers

[Architecture](ARCHITECTURE.md) · [Plugin Guide](PLUGINS_AI_GUIDE.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md) · [Issues](https://github.com/MrGiperTroll/Zenith-Launcher/issues)

<details>
<summary>How to build from source</summary>

Requires **Windows 10/11 (x64)**, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and optionally [Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer.

```powershell
git clone https://github.com/MrGiperTroll/Zenith-Launcher.git
cd Zenith-Launcher

# Build Debug / Release
dotnet build ZenithLauncher.csproj -c Debug
dotnet build ZenithLauncher.csproj -c Release

# Run tests
dotnet test tests\ZenithLauncher.Tests\ZenithLauncher.Tests.csproj

# Build the Windows installer
powershell -ExecutionPolicy Bypass -File installer\Build-Installer.ps1
```

</details>

---

<sub>NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.</sub>
