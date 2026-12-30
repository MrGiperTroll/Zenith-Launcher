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

Follow the [verification gate](docs/VERIFICATION.md#reproduce-the-checks) for code changes: strict Windows builds and tests in both Debug and Release, and the independent Node Worker tests. These commands mirror CI. Documentation-only changes require checking affected links, commands and claims. Include actual results and note checks you could not run.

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

- **Bindings:** Built on Avalonia 12 and `CommunityToolkit.Mvvm`. Declare `x:DataType` on Views, Windows, and DataTemplates and verify compiled bindings are enabled.
- **Themes:** Don't hardcode hex colors or brushes in AXAML or view code. Use `{DynamicResource *Brush}` and `{DynamicResource AppFontFamily}` so themes apply without restarting.
- **Translations:** Use `{l10n:Tr <key>}` in AXAML and `L10n.T("<key>")` in C#. Keep all dictionaries in [Locales](Services/Localization/Locales/) in sync, including the extra Klingon dictionary. Check keys and format arguments with [ReleaseLocalizationTests](tests/ZenithLauncher.Tests/ReleaseLocalizationTests.cs).
- **File size:** Keep files focused on coherent responsibilities inside their folders (`Services/`, `ViewModels/`, `Views/`, `Controls/`). Do not split solely by line count.
- **Keep docs in sync:**
  - Update [ARCHITECTURE.md](ARCHITECTURE.md) in the same commit if you add, move, or rename modules or entry points.
  - Update [PLUGINS_AI_GUIDE.md](PLUGINS_AI_GUIDE.md) in the same commit if you change `ZenithLauncher.PluginApi`, JS runtime APIs, UI slots, or plugin permissions.

## Building the installer

Install Inno Setup 6. Run installer/Build-Installer.ps1 for local unsigned tests under bin/unsigned-local. For distribution follow the [Code signing policy](docs/CODE_SIGNING.md).

## Pull Requests

1. Branch off `main` with one focused change per PR.
2. Keep diffs clean — no temporary files or unrelated formatting changes.
3. Explain what changed, why, and how you tested it (add screenshots for UI changes).
4. Follow the [Code of Conduct](CODE_OF_CONDUCT.md).
