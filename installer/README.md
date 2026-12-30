# Zenith Launcher - Release / Installer

Prepares a self-contained, single-file `win-x64` Release build and packages it
into a Windows installer via **Inno Setup 6** using the clean, stock **Modern**
light wizard (no custom skins, no external theming DLLs).

## Prerequisites

- .NET SDK 10
- **Inno Setup 6** (the build script auto-detects `ISCC.exe`, e.g. from
  `%LOCALAPPDATA%\Programs\Inno Setup 6`). Install with:
  `winget install --id JRSoftware.InnoSetup --exact`

## Signed releases

Follow the [signing policy](../docs/CODE_SIGNING.md) for verified Windows distribution, including the published version-specific unsigned exceptions. Use the Signed Windows release workflow on reviewed main for signed releases. The Authenticode publisher is determined by the signing certificate. For a version-specific exception with project-signed metadata, use the protected Project-signed update candidate workflow and owner review; the installer/portable remain Windows-unsigned. Local test builds are not distributable release assets.

## Local test builds

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File installer\Build-Installer.ps1
```

Optional flags: `-Version <major.minor.patch>` (defaults to `ZenithLauncher.csproj`) and `-SkipTests`.

What it does:

1. Runs the Release test suite (`tests\ZenithLauncher.Tests`).
2. `dotnet publish` → `publish\win-x64-singlefile\` (self-contained, single-file,
   x64, via `Properties\PublishProfiles\win-x64-singlefile.pubxml`), then stages
   `PLUGINS_AI_GUIDE.md`, `ZenithLauncher.PluginApi.dll`, and `BundledPlugins\`.
3. Compiles the installer → `bin\unsigned-local\ZenithLauncher_Setup_v1.8.6.exe`.

## Privacy and license checks

The installer displays Privacy.txt before installation. On a clean installation leave the Discord task unchecked and verify that Rich Presence stays off. Repeat with explicit opt-in. Upgrade with both saved settings and verify the existing choice wins. Portable starts with sharing off on a fresh configuration.

Write-Notices.ps1 checks the Windows dependency list against installer/licenses/packages.txt, then stages the notices for both formats. Review [third-party components](../docs/SIGNPATH_REVIEW.md) when a package or asset changes.

## Installer behaviour (`installer\setup.iss`)

- **Clean standard Modern wizard** — `WizardStyle=modern`, native light background,
  standard Windows controls and system text. No custom styling code, VCL styles or
  wizard images.
- **Installer metadata publisher**: `MrGiperTroll`.
- **Icon**: the launcher icon (`Assets\app.ico`) is used for both the installer file
  (`SetupIconFile`) and the app shortcuts. No image in the wizard header.
- **Destination**: `%LOCALAPPDATA%\Zenith Launcher`
  (no admin required, per-user install).
- **Shortcuts**: Desktop + Start Menu, using the app icon
  (`Assets\app.ico`).
- **Uninstall**: standard Add/Remove Programs registration
  (`{B4E7A3F1-7D2C-4A8E-9F0B-3C6D5E8A1F2B}`), driven by the generated
  `unins000.exe`. User data in `%APPDATA%\.zenith` is intentionally kept.
- **Tasks**: "Desktop shortcut" (opt-in), "Start Menu shortcut" (default on).

## Files

| File | Purpose |
|------|---------|
| `setup.iss` | Inno Setup script (standard Modern install logic) |
| `Build-Installer.ps1` | One-shot test, publish &amp; installer build |

## Silent install and uninstall in a disposable Windows VM

```powershell
# install silently (with both shortcut tasks)
bin\unsigned-local\ZenithLauncher_Setup_v1.8.6.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /MERGETASKS=desktopicon,startmenu

# uninstall silently
& "$env:LOCALAPPDATA\Zenith Launcher\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
```
