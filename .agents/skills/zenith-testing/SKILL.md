---
name: zenith-testing
description: Write, select or diagnose Zenith Launcher xUnit v3 and Avalonia Headless regression tests, including localization, UI, services and plugin lifecycle.
---

# Regression workflow

Run from the directory containing ZenithLauncher.csproj. Look for the nearest test in tests/ZenithLauncher.Tests/ and describe the observable failure before writing a new case.

- For a service, use a focused Fact or Theory. Exercise success and the relevant failure, retry or cancellation path. Prefer controlled completions and fake services to arbitrary sleeps or external network calls. Pass TestContext.Current.CancellationToken where supported.
- For settings or files, use TempAppDataScope from TestFixtures.cs. Keep writes in its temporary directory. Dispose services and restore changed global state. Never use real profiles, credentials or game data.
- For Avalonia controls, follow LiveThemeTests.cs. Use AvaloniaFact, show a test window, drive the affected interaction, assert visible state and close the window in finally. Preserve TestAppBuilder.cs assembly isolation and serial execution.
- For a selection-driven operation, choose a nondefault input and a deliberately conflicting default/latest candidate, then assert not only the visible list but also the exact service request and persisted/downloaded result. Change navigation or selection before a controlled asynchronous completion; ensure the old completion cannot update the new context. Cover failure, retry and cancellation where they affect the same contract.
- For translations, check the dictionaries in ReleaseLocalizationTests.cs. The test covers keys and format arguments. Review meaning and layout separately.

Run one matching class first, for example

~~~powershell
dotnet test tests/ZenithLauncher.Tests/ZenithLauncher.Tests.csproj --filter FullyQualifiedName~ReleaseLocalizationTests --disable-build-servers -nr:false
~~~

Check that tests actually matched. For production changes, demonstrate the regression before and after the fix when practical. Follow AGENTS.md for the full gate. Avoid concurrent builds writing the same configuration. Distinguish restore, build, fixture and assertion failures. Report the configuration, counts and any skipped checks. A previous binary cannot verify new code.
