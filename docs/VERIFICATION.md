# Verifying Zenith Launcher

Start with the revision you want to check. The [Windows CI history](https://github.com/MrGiperTroll/Zenith-Launcher/actions/workflows/ci.yml) shows which commits were built. Open a run for the matching commit, select **build-and-test (Debug)** or **build-and-test (Release)**, then expand **Run test suite** to see failures, passes and skips.

For [v1.8.1](https://github.com/MrGiperTroll/Zenith-Launcher/tree/v1.8.1), commit `585d196942940c887483aee6294e436ce69e0a5a`, [both Windows jobs](https://github.com/MrGiperTroll/Zenith-Launcher/actions/runs/52635339846) reported **810 passed, 0 failed, 0 skipped**. This is one suite run in two configurations, not 1,620 different tests. These results do not apply to a later commit or attest to the contents of a downloaded file.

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

The [v1.8.1 release](https://github.com/MrGiperTroll/Zenith-Launcher/releases/tag/v1.8.1) also received a separate Windows portable startup check: a fresh data directory, a visible main window, both bundled plugins present on disk and a normal exit. This was not a full gameplay or installer test. A real signed-to-signed update, including certificate rotation and Windows trust-chain validation, requires separate end-to-end verification with actual signed release artifacts; this guide does not attest to such a run. For release checksums and publisher verification, see [Security](../SECURITY.md) and the [code signing policy](CODE_SIGNING.md).
