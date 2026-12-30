# Verifying Zenith Launcher

Start with the revision you want to check. The [Windows CI history](https://github.com/MrGiperTroll/Zenith-Launcher/actions/workflows/ci.yml) shows which commits were built. Open a run for the matching commit, select **build-and-test (Debug)** or **build-and-test (Release)**, then expand **Run test suite** to see failures, passes and skips.

### Published result: v1.8.4

The [release](https://github.com/MrGiperTroll/Zenith-Launcher/releases/tag/v1.8.4) points to [commit `c12da33`](https://github.com/MrGiperTroll/Zenith-Launcher/commit/c12da33fdab8938274e957ca9a5f22d9457ee194). Its [CI run](https://github.com/MrGiperTroll/Zenith-Launcher/actions/runs/52728690096) passed all three jobs. Local release checks on that revision passed 865 of 865 launcher tests in Debug, the same 865 in Release, and 9 of 9 Worker tests. These checks do not establish publisher identity or malware safety.

### Published result: v1.8.3

[CI run for commit `158d55e`](https://github.com/MrGiperTroll/Zenith-Launcher/actions/runs/52646915949) on [the tagged source](https://github.com/MrGiperTroll/Zenith-Launcher/tree/v1.8.3):

| Job | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| [Windows / Debug](https://github.com/MrGiperTroll/Zenith-Launcher/actions/runs/52646915949/job/162922354553) | 860 | 0 | 0 |
| [Windows / Release](https://github.com/MrGiperTroll/Zenith-Launcher/actions/runs/52646915949/job/162922354644) | 860 | 0 | 0 |
| [Worker / Node](https://github.com/MrGiperTroll/Zenith-Launcher/actions/runs/52646915949/job/162922354007) | 7 | 0 | 0 |

Debug and Release run the same launcher suite. These counts describe this commit, not later working trees, coverage percentages or a malware scan.

## Look up a check

| Question | Evidence in this repository |
| --- | --- |
| Does the interface respond to the keyboard? | [DisclosureKeyboardTests](../tests/ZenithLauncher.Tests/DisclosureKeyboardTests.cs) sends Enter and Space to a settings control. In the gallery it opens a card, dismisses it with Escape and checks that focus returns to that card. |
| Does a theme change reach existing controls? | [LiveThemeTests](../tests/ZenithLauncher.Tests/LiveThemeTests.cs) opens a headless window, changes themes and checks the rendered control tree, focus and contrast of selected elements. |
| Are cancelled launches and interrupted downloads exercised? | [LaunchCancelTests](../tests/ZenithLauncher.Tests/LaunchCancelTests.cs) and [InterruptedDownloadTests](../tests/ZenithLauncher.Tests/InterruptedDownloadTests.cs) contain regression cases. |
| Where are storage, accounts and plugins checked? | See [ProfileStorageSafetyTests](../tests/ZenithLauncher.Tests/ProfileStorageSafetyTests.cs), [AccountFlowTests](../tests/ZenithLauncher.Tests/AccountFlowTests.cs) and [plugin tests](../tests/ZenithLauncher.Tests/Plugins/). |
| Does switching author pages preserve the current loading state? | [AuthorProfileLifetimeTests](../tests/ZenithLauncher.Tests/AuthorProfileLifetimeTests.cs) exercises the data/card boundary and asynchronous author loading. |
| Do file actions and settings search match the visible intent? | [FileAndSettingsContractTests](../tests/ZenithLauncher.Tests/FileAndSettingsContractTests.cs) covers file toggles, world ZIP import and localized settings search. |
| Do profile creation and clone commands preserve their selected inputs? | [ProfileUiContractTests](../tests/ZenithLauncher.Tests/ProfileUiContractTests.cs) covers superseded loader requests, wizard reset and validity, clone overrides and a disabled launch action without a profile. |
| Does a catalog filter constrain the artifact that actually installs? | [CatalogSelectionContractTests](../tests/ZenithLauncher.Tests/CatalogSelectionContractTests.cs) covers pinned datapacks, detail filter selection, quick modpack version/loader constraints, source isolation and manifest metadata. |
| How are language files checked? | [ReleaseLocalizationTests](../tests/ZenithLauncher.Tests/ReleaseLocalizationTests.cs) compares keys and format arguments. It does not judge the wording of translations. |

These are examples, not a coverage percentage. Browse the [complete test project](../tests/ZenithLauncher.Tests/) for the assertions and fixtures. The [Avalonia test host](../tests/ZenithLauncher.Tests/TestAppBuilder.cs) runs headless; it does not exercise the Windows compositor, measure real animation frame times, or sign into a live Minecraft account.

The [plugin manager](../Services/Plugins/PluginManager.cs) has dedicated [discovery and trust](../tests/ZenithLauncher.Tests/Plugins/PluginDiscoveryAndTrustTests.cs), [retirement](../tests/ZenithLauncher.Tests/Plugins/ManagerRetirementTests.cs) and [managed callback drain](../tests/ZenithLauncher.Tests/Plugins/ManagedPluginDrainTests.cs) tests. These check host behavior; they do not certify arbitrary DLLs as safe.

## Reproduce the checks

From the repository root on Windows with the .NET 10 SDK:

```powershell
git rev-parse HEAD
dotnet test tests/ZenithLauncher.Tests/ZenithLauncher.Tests.csproj -c Debug --filter "FullyQualifiedName~DisclosureKeyboardTests"
```

Check that tests matched the filter. For the full launcher suite, use the [same build and test steps as CI](../.github/workflows/ci.yml):

```powershell
foreach ($configuration in 'Debug', 'Release') {
    dotnet build ZenithLauncher.csproj -c $configuration --no-incremental -warnaserror --disable-build-servers -nr:false
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $configuration" }
    dotnet test tests/ZenithLauncher.Tests/ZenithLauncher.Tests.csproj -c $configuration -warnaserror --disable-build-servers -nr:false
    if ($LASTEXITCODE -ne 0) { throw "Tests failed: $configuration" }
}
```

For the Cloudflare Worker, run `node --test deploy/cloudflare-worker/worker.test.mjs` from the repository root with Node.js 22. The [Worker tests](../deploy/cloudflare-worker/worker.test.mjs) run separately from the Windows suite. They do not deploy to Cloudflare or verify production configuration.

A Worker rollout requires the `REQUEST_QUOTA` Durable Object binding and its SQLite-backed `RequestQuota` migration in [wrangler.toml](../deploy/cloudflare-worker/wrangler.toml). Review the configured limits and HTTPS provider endpoints before deploying. Metered requests return HTTP 503 if the quota binding is unavailable. See the [Worker deployment guide](../deploy/cloudflare-worker/README.md).

The [v1.8.3 release](https://github.com/MrGiperTroll/Zenith-Launcher/releases/tag/v1.8.3) also received a separate Windows portable startup check: a fresh data directory, a visible main window, both bundled plugins present on disk and a normal exit. This was not a full gameplay or installer test. A real signed-to-signed update, including certificate rotation and Windows trust-chain validation, requires separate end-to-end verification with actual signed release artifacts; this guide does not attest to such a run. For release checksums and publisher verification, see [Security](../SECURITY.md) and the [code signing policy](CODE_SIGNING.md).

The [v1.8.0 release workflow snapshot](archived-release-1.8.0.yml.txt) is historical text, not a runnable release workflow. For the current OAuth relay, run its [Node tests](../deploy/cloudflare-worker/worker.test.mjs) on Node 22 or later; local fixtures do not authenticate against Microsoft or deploy a Worker.

### Portable startup measurement

In a disposable, disconnected Windows VM, run from the repository root:

```powershell
./tools/Measure-PortableStartup.ps1 -PortableExe 'C:\bench\Zenith Launcher.exe' -Runs 5 -SampleSeconds 5
```

The [measurement script](../tools/Measure-PortableStartup.ps1) records the executable hash/version, hardware, OS and raw samples. Startup ends at the first nonzero main-window handle (polled about every 25 ms), not when the UI becomes interactive. CPU time covers the sampled interval; private working set is sampled at its end. Run one uses fresh temporary data; later runs reuse it. Neither mode clears the Windows file cache. Compare like machines, artifact builds and run conditions; this procedure alone is not a performance result.
