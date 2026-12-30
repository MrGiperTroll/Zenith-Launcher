# Zenith Launcher

This directory contains the Git repository. Run commands here. Read the relevant sections of [ARCHITECTURE.md](ARCHITECTURE.md) first, then [PROJECT.md](PROJECT.md) for the affected domain. Follow explicit user instructions and preserve unrelated changes. Repository rules supersede external design presets and legacy workspace skills.

## Choose the smallest relevant workflow

Open the listed SKILL.md directly if skill discovery is unavailable. Combine workflows only where the task overlaps.

- AXAML, bindings, view models or strings → [avalonia-dev](.agents/skills/avalonia-dev/SKILL.md).
- Design or redesign → [anti-ai-slop-ui](.agents/skills/anti-ai-slop-ui/SKILL.md). Before finishing UI changes → [zenith-ui-review](.agents/skills/zenith-ui-review/SKILL.md).
- Transitions, tabs, scrolling and motion settings → [zenith-motion](.agents/skills/zenith-motion/SKILL.md).
- Launch, Java, downloads, accounts, persistence and concurrency → [launcher-core-safety](.agents/skills/launcher-core-safety/SKILL.md).
- JS or .NET plugins, permissions and unload → [plugin-dev-and-lifecycle](.agents/skills/plugin-dev-and-lifecycle/SKILL.md).
- Regression tests, headless UI and test failures → [zenith-testing](.agents/skills/zenith-testing/SKILL.md).
- Release preparation and publishing → [windows-release](.agents/skills/windows-release/SKILL.md).

## Implementation

- Use ZenithLauncher.csproj for current .NET, Avalonia and product versions. Keep CommunityToolkit.Mvvm UI state separate from networking, parsing and disk I/O. Aim for focused files of roughly 400–600 lines or fewer. Keep tests, mocks and fixtures under tests/ZenithLauncher.Tests/. Leave no temporary files in the root.
- Use dynamic theme resources and localized UI strings. Update **all** Locale*.cs dictionaries covered by ReleaseLocalizationTests, including LocaleTlh. Keep keys and format arguments identical across languages.
- Use ZenithPaths, LauncherLog and AtomicFileWriter. Preserve data on failure and cancellation. Never execute unapproved plugins. Keep Jint limits active across nested callbacks.
- Update ARCHITECTURE.md in the same commit for module, service, view, view model, entry point, contract or data-flow changes. Keep it a compact map (about 120–200 lines). Update PLUGINS_AI_GUIDE.md in the same commit for plugin API, UI slot or permission changes.

## Verification and Git

[Verification guide](docs/VERIFICATION.md): test entry points, reproducible commands, and the limits of headless UI tests.

Inspect git status, unstaged and staged diffs before editing. Add regression coverage for behavior changes. Run these checks before committing. Require zero warnings, errors and failed tests.

~~~powershell
dotnet build ZenithLauncher.csproj -c Debug --no-incremental -warnaserror --disable-build-servers -nr:false
dotnet build ZenithLauncher.csproj -c Release --no-incremental -warnaserror --disable-build-servers -nr:false
dotnet test tests/ZenithLauncher.Tests/ZenithLauncher.Tests.csproj --disable-build-servers -nr:false
~~~

Report actual checks, failures and skipped manual checks separately. Never infer visual success from a build. If verification fails, explain the blocker and leave changes uncommitted.

After successful verification, commit completed changes unless instructed otherwise. Inspect git status and git diff --stat, stage only task-owned changes, then review git diff --cached. Preserve unrelated staging. One logical change per commit, no empty commits. Use English Conventional Commits per CONTRIBUTING.md (lowercase imperative, ≤72 characters, no final period).

Push, tag or publish only on explicit request. Hard resets, rebases and force operations require explicit authorization.

## Windows release signing

Use [Code signing policy](docs/CODE_SIGNING.md). Version 1.8.0 shipped unsigned before enrollment. The repository owner has expressly approved unsigned releases 1.8.1, 1.8.2 and 1.8.3 only, after the full verification gate, with an explicit unsigned warning and SHA256SUMS.txt. This exception does not apply to any other version. All Windows releases after 1.8.3 require verified signatures through .github/workflows/signed-windows.yml from reviewed main. Require green Release tests, signed launcher before packaging, signed installer after Inno Setup, trusted publisher and timestamp validation, then final SHA256SUMS.txt. Publish only verified-windows-release with explicit authorization, except for the specifically verified unsigned assets for 1.8.1, 1.8.2 and 1.8.3. Never distribute unverified local builds, unsigned intermediates or self-signed substitutes. If signing is unavailable for any other release, stop and report the missing credential or approval. Never put signing secrets in chat or Git.
