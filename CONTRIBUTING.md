# Contributing

Zenith Launcher is developed and maintained by **MrGiperTroll**. Bug reports, translation fixes, plugins, and pull requests are all welcome.

## What You Need

- **Windows 10 or 11 (x64)**
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) *(optional, only for building the `.exe` installer)*

## Getting Started

1. Fork the repo and clone it:
   ```bash
   git clone https://github.com/<your-username>/Zenith-Launcher.git
   cd Zenith-Launcher
   ```
2. Skim [ARCHITECTURE.md](ARCHITECTURE.md) to see where things live.
3. Build and run:
   ```bash
   dotnet build ZenithLauncher.csproj -c Debug
   dotnet run --project ZenithLauncher.csproj -c Debug
   ```

## Before Opening a PR

Make sure both Debug and Release build with **0 warnings and 0 errors**:

```bash
dotnet build ZenithLauncher.csproj -c Debug
dotnet build ZenithLauncher.csproj -c Release
```

Run the test suite:

```bash
dotnet test tests/ZenithLauncher.Tests/ZenithLauncher.Tests.csproj
```

## Commit Messages

Use [Conventional Commits](https://www.conventionalcommits.org/) in English:

```text
<type>(<scope>): <short imperative summary>
```

- **Types:** `feat`, `fix`, `refactor`, `perf`, `docs`, `test`, `style`, `chore`
- **Format:** lowercase, imperative mood, max 72 characters, no trailing period
- **Examples:**
  - `feat(catalog): support filtering datapacks by world`
  - `fix(launch): preserve custom java path on profile save`
  - `docs(readme): update build instructions`

## Code & UI Rules

- **Bindings:** Built on Avalonia 12 and `CommunityToolkit.Mvvm`. Declare `x:DataType` on Views, Windows, and DataTemplates.
- **Themes:** Don't hardcode hex colors or brushes in AXAML or view code. Use `{DynamicResource *Brush}` and `{DynamicResource AppFontFamily}` so themes apply without restarting.
- **Translations:** Use `{l10n:Tr <key>}` in AXAML and `L10n.T("<key>")` in C#. Keep all dictionaries in [Locales](Services/Localization/Locales/) in sync, including the extra Klingon dictionary. Check keys and format arguments with [ReleaseLocalizationTests](tests/ZenithLauncher.Tests/ReleaseLocalizationTests.cs).
- **File size:** Keep files focused (around 400–600 lines max) inside their folders (`Services/`, `ViewModels/`, `Views/`, `Controls/`).
- **Keep docs in sync:**
  - Update [ARCHITECTURE.md](ARCHITECTURE.md) in the same commit if you add, move, or rename modules or entry points.
  - Update [PLUGINS_AI_GUIDE.md](PLUGINS_AI_GUIDE.md) in the same commit if you change `ZenithLauncher.PluginApi`, JS runtime APIs, UI slots, or plugin permissions.

## Building the Installer

Requires **Inno Setup 6** (`winget install --id JRSoftware.InnoSetup --exact`). The script runs the Release test suite, publishes a self-contained single-file `win-x64` build, stages `PLUGINS_AI_GUIDE.md`, `ZenithLauncher.PluginApi.dll`, and bundled plugins, then compiles `Output\ZenithLauncher_Setup_v<Version>.exe`:

```powershell
powershell -ExecutionPolicy Bypass -File installer\Build-Installer.ps1
```

Optional flags:

- `-Version <major.minor.patch>` — overrides the version from `ZenithLauncher.csproj`
- `-SkipTests` — skips running the Release test suite (for quick local packaging only)

Generate the release checksum next to the installer:

```powershell
Get-FileHash .\Output\ZenithLauncher_Setup_v<Version>.exe -Algorithm SHA256
```

### Code Signing (SignPath Foundation)

Installers built locally are unsigned (see [SECURITY.md](SECURITY.md)). To eliminate Windows SmartScreen warnings on public releases without a paid certificate, open-source builds can be signed for free through [SignPath Foundation](https://signpath.org/open-source) (this repo already uses the OSI-approved [MIT License](LICENSE)):

1. Add a GitHub Actions release workflow that builds and packages the installer via `installer\Build-Installer.ps1` (SignPath requires CI/CD signing, not local signing).
2. Add a public code signing policy stating that only official release builds from GitHub Actions are signed.
3. Submit the repository to SignPath Foundation. Once approved, the certificate publisher will be **SignPath Foundation** rather than **MrGiperTroll**.

## Pull Requests

1. Branch off `main` with one focused change per PR.
2. Keep diffs clean — no temporary files or unrelated formatting changes.
3. Explain what changed, why, and how you tested it (add screenshots for UI changes).
4. Follow the [Code of Conduct](CODE_OF_CONDUCT.md).
