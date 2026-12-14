# Contributing

Bug reports, translation fixes, plugins, and pull requests are all welcome.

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

If you also have `ZenithLauncher.Tests` checked out next to the repo:

```bash
dotnet test ../ZenithLauncher.Tests/ZenithLauncher.Tests.csproj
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
- **Translations (6 languages):** Don't hardcode UI text. Use `{l10n:Tr <key>}` in AXAML and `L10n.T("<key>")` in C#, and add new keys to all 6 locales (`en`, `uk`, `ru`, `tr`, `de`, `fr`) in `Services/Localization/Locales/`.
- **File size:** Keep files focused (around 400–600 lines max) inside their folders (`Services/`, `ViewModels/`, `Views/`, `Controls/`).
- **Keep docs in sync:**
  - Update [ARCHITECTURE.md](ARCHITECTURE.md) in the same commit if you add, move, or rename modules or entry points.
  - Update [PLUGINS_AI_GUIDE.md](PLUGINS_AI_GUIDE.md) in the same commit if you change `ZenithLauncher.PluginApi`, JS runtime APIs, UI slots, or plugin permissions.

## Pull Requests

1. Branch off `main` with one focused change per PR.
2. Keep diffs clean — no temporary files or unrelated formatting changes.
3. Explain what changed, why, and how you tested it (add screenshots for UI changes).
4. Follow the [Code of Conduct](CODE_OF_CONDUCT.md).
