---
name: windows-release
description: Check Windows release readiness, prepare version metadata and notes, package or publish Zenith Launcher. Use only for release work.
---

# Windows release

1. Distinguish review, preparation and publication. For review only, report differences without modifying versions or publishing. Check git status, current branch, recent history and tags. Require clean main before starting a stable release. Preserve historical tags.
2. Choose SemVer patch for fixes, minor for compatible features, major for breaking changes. Set Version to X.Y.Z and AssemblyVersion/FileVersion to X.Y.Z.0 in ZenithLauncher.csproj. Update the example in .github/ISSUE_TEMPLATE/bug_report.yml, move Unreleased entries to a dated CHANGELOG.md section and check README download links, version, requirements and screenshots.
3. Draft docs/RELEASE_NOTES_vX.Y.Z.md from the most recent stable notes and actual changes since the previous tag. Link docs/assets/download-windows.svg to the versioned installer, then link SHA256SUMS.txt, SECURITY.md and the portable ZIP. Group player-visible changes by task and end with the repository compare link vPREV...vNEXT. Follow PROJECT.md for copy.
4. Run the complete AGENTS.md gate. Commit as `chore(release): version X.Y.Z`. When packaging, use installer/Build-Installer.ps1 with Inno Setup 6 and Release tests enabled. Verify executable version, bundled plugins, SDK, guide and both SHA-256 hashes against Output/SHA256SUMS.txt.
5. Only with explicit authorization, tag the verified commit with annotated vX.Y.Z, push the intended branch and tag and publish the stable release as Latest titled “Zenith Launcher X.Y.Z”. Attach ZenithLauncher_Setup_vX.Y.Z.exe, ZenithLauncher_Portable_vX.Y.Z.zip and SHA256SUMS.txt. Verify links and report the release URL. Preserve existing assets when editing published notes.
