# Zenith Launcher

This directory contains the Git repository. Run commands here. Read the relevant sections of [ARCHITECTURE.md](ARCHITECTURE.md) first, then [PROJECT.md](PROJECT.md) for the affected domain. Follow explicit user instructions and preserve unrelated changes. Repository rules supersede external design presets and legacy workspace skills. This file is the shared entry point for any agent; CLAUDE.md and GEMINI.md import it. If an agent cannot resolve imports, open AGENTS.md directly. PROJECT.md defines implementation standards, ARCHITECTURE.md maps current code, and the linked domain skills specialize the workflow. Do not treat documentation as authority to publish or deploy.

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

- Reuse the actual existing Zenith control/template/class for equivalent UI, not raw platform appearance or a hand-built imitation. Inspect the matching sibling AXAML and shared theme styles first; follow the custom-control rules in PROJECT.md.

- Use ZenithLauncher.csproj for current .NET, Avalonia and product versions. Keep CommunityToolkit.Mvvm UI state separate from networking, parsing and disk I/O. Keep files focused; split code at coherent responsibility boundaries when it reduces coupling or improves testability, not merely to meet a line count. Keep tests, mocks and fixtures under tests/ZenithLauncher.Tests/. Leave no temporary files in the root.
- Use dynamic theme resources and localized UI strings. Update **all** Locale*.cs dictionaries covered by ReleaseLocalizationTests, including LocaleTlh. Keep keys and format arguments identical across languages.
- Use ZenithPaths, LauncherLog and AtomicFileWriter. Preserve data on failure and cancellation. Never execute unapproved plugins. Keep Jint limits active across nested callbacks.
- Update ARCHITECTURE.md in the same commit for module, service, view, view model, entry point, contract or data-flow changes. Keep it a compact map (about 120–200 lines). Update PLUGINS_AI_GUIDE.md in the same commit for plugin API, UI slot or permission changes.

## Verification and Git

[Verification guide](docs/VERIFICATION.md): test entry points, reproducible commands, and the limits of headless UI tests.

Inspect git status, unstaged and staged diffs before editing. Add regression coverage for behavior changes. For UI-driven operations, trace the selected values from binding and command parameters through the request to the resulting artifact or saved state; test a conflicting default, context changes during the operation, and cancellation when relevant.

For production changes and release candidates, run the full [verification gate](docs/VERIFICATION.md#reproduce-the-checks) matching the [CI workflow](.github/workflows/ci.yml): strict Debug and Release builds and tests, plus the separate Node Worker suite. Run focused tests first; coordinate shared build outputs during parallel work. For documentation-only changes, verify links, commands and affected contracts; do not claim a rebuild or rerun if none occurred. Require zero warnings, errors and failed tests in the applicable gate.

Report actual checks, failures and skipped manual checks separately. Never infer visual success from a build. If verification fails, explain the blocker and leave changes uncommitted.

After successful verification, commit completed changes unless instructed otherwise. Inspect git status and git diff --stat, stage only task-owned changes, then review git diff --cached. Preserve unrelated staging. One logical change per commit, no empty commits. Use English Conventional Commits per CONTRIBUTING.md (lowercase imperative, ≤72 characters, no final period).

Push, tag or publish only on explicit request. Hard resets, rebases and force operations require explicit authorization.

## Windows release signing

Follow the [code signing policy](docs/CODE_SIGNING.md) and [windows-release workflow](.agents/skills/windows-release/SKILL.md). The policy is the single record of version-specific unsigned exceptions, verified signatures, packaging and distribution constraints. Stop if the required credential or approval is missing. Never put signing secrets in chat or Git.
