# Contributing to Zenith Launcher

Thank you for your interest in contributing to Zenith Launcher! Whether you are reporting a bug, improving translations, writing a plugin, or submitting a pull request, your help is welcome.

## Prerequisites

- **OS:** Windows 10 or Windows 11 (x64)
- **SDK:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- **Optional:** [Inno Setup 6](https://jrsoftware.org/isinfo.php) (only needed if you want to build the Windows `.exe` installer)

## Getting Started

1. Fork the repository and clone your fork:
   ```bash
   git clone https://github.com/<your-username>/Zenith-Launcher.git
   cd Zenith-Launcher
   ```
2. Read [ARCHITECTURE.md](ARCHITECTURE.md) to orient yourself in the subsystem layout and data flows.
3. Build and run in Debug mode:
   ```bash
   dotnet build ZenithLauncher.csproj -c Debug
   dotnet run --project ZenithLauncher.csproj -c Debug
   ```

## Verification Before Opening a PR

All pull requests must build cleanly with **0 warnings and 0 errors** in both Debug and Release configurations:

```bash
dotnet build ZenithLauncher.csproj -c Debug
dotnet build ZenithLauncher.csproj -c Release
```

If you have the `ZenithLauncher.Tests` suite checked out alongside the repository:

```bash
dotnet test ../ZenithLauncher.Tests/ZenithLauncher.Tests.csproj
```

## Commit Style

We follow [Conventional Commits](https://www.conventionalcommits.org/) in **English**:

```text
<type>(<scope>): <concise imperative summary>
```

- **Allowed types:** `feat`, `fix`, `refactor`, `perf`, `docs`, `test`, `style`, `chore`
- **Rules:** lowercase, imperative mood, `<= 72` characters, no trailing period.
- **Examples:**
  - `feat(catalog): support filtering datapacks by world`
  - `fix(launch): preserve custom java path on profile save`
  - `docs(readme): update build instructions`

## Coding & UI Standards

- **MVVM & Compiled Bindings:** Built on Avalonia 12 and `CommunityToolkit.Mvvm`. Always declare `x:DataType` on Views, Windows, and DataTemplates.
- **Dynamic Theming:** Never hardcode literal hex colors or brushes in AXAML or view code. Always use `{DynamicResource *Brush}` and `{DynamicResource AppFontFamily}` so live theme switching works without restart.
- **Localization (6 Languages):** Never hardcode user-facing UI strings. Use `{l10n:Tr <key>}` in AXAML and `L10n.T("<key>")` in C#, and add new keys to all 6 locales (`en`, `uk`, `ru`, `tr`, `de`, `fr`) under `Services/Localization/Locales/`.
- **Modularity:** Keep files focused (~400–600 lines max) inside their domain subfolders (`Services/`, `ViewModels/`, `Views/`, `Controls/`).
- **Documentation Sync:**
  - Update [ARCHITECTURE.md](ARCHITECTURE.md) in the same commit when adding, moving, or renaming modules or entry points.
  - Update [PLUGINS_AI_GUIDE.md](PLUGINS_AI_GUIDE.md) in the same commit when changing `ZenithLauncher.PluginApi`, JS runtime APIs, UI slots, or plugin permissions.

## Pull Request Process

1. Create a focused branch from `main` (one logical change per PR).
2. Keep diffs clean and free of temporary files or unrelated formatting churn.
3. Describe **what** changed, **why**, and how you verified it (include screenshots for UI changes).
4. Follow the [Code of Conduct](CODE_OF_CONDUCT.md) in all discussions and reviews.
