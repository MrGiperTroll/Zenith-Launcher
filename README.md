<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="docs/assets/hero-banner.png" width="100%" alt="Zenith Launcher for Minecraft on Windows"/></a>
</p>

Import your Minecraft profiles from Prism Launcher or MultiMC, or start with a fresh installation. Browse Modrinth and CurseForge together and choose which profile gets each mod.

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

<p align="center">
  <sub><a href="docs/CODE_SIGNING.md">Code signing policy</a> · Versions 1.8.0, 1.8.1, 1.8.2 and 1.8.3 are unsigned. Verify SHA256SUMS.txt before running them. Stop on antivirus warnings and report the exact detection.</sub>
</p>

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest"><img src="docs/assets/badge-release.svg" alt="Latest Release"/></a>
  <img src="docs/assets/badge-platform.svg" alt="Windows 10/11 x64"/>
  <a href="LICENSE"><img src="docs/assets/badge-license.svg" alt="MIT License"/></a>
  <img src="docs/assets/badge-languages.svg" alt="10 Languages"/>
</p>

## Get started on Windows 10 or 11 (x64)

1. Open the [latest release](https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest). Under **Assets**, download `ZenithLauncher_Setup_v<version>.exe`. You can [verify the download](SECURITY.md) with `SHA256SUMS.txt`.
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

Check the publisher and the [Code signing policy](docs/CODE_SIGNING.md) before running any installer. A Defender threat detection is different: keep the file blocked and check the [download verification guidance](SECURITY.md#verifying-downloads).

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

Zenith does not collect analytics or tracking data. Discord Rich Presence is optional and can display your launcher and game activity. You can turn it off in system settings. See [Privacy & Local Data](SECURITY.md#privacy--local-data) for network services and optional crash analysis.

</details>

## For developers

[How Zenith is tested](docs/VERIFICATION.md): inspect keyboard and theme checks, find the Windows CI run for a release, or run the suite yourself.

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
