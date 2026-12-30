using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.ViewModels;
using static ZenithLauncher.Tests.Plugins.PluginV3NavigationTests;

namespace ZenithLauncher.Tests.Plugins;

public class PluginV3ServiceTests
{
    private static readonly byte[] FakeModJarBytes = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00];

    [AvaloniaFact]
    public async Task ManagedReloadDisableAndFailedInitializationRemoveAllRegistrations()
    {
        using var data = new TempAppDataScope();
        var launch = new FakeLaunchService();
        using var vm = new MainWindowViewModel(launch, accountService: new FakeAccountService());
        var manager = vm.PluginsManager;
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var dll = Path.Combine(PluginTestHelpers.FindZenithLauncherProjectDir(), "tests", "ZenithLauncher.Tests", "Fixtures",
            "V3TestPlugin", "bin", output.Parent!.Name, output.Name, "V3TestPlugin.dll");
        var cached = vm.PluginServices.TryGet<ILaunchService>()!;
        Assert.True(await manager.InstallFromFileAsync(dll));
        await manager.ReloadPluginsAsync();
        var weak = manager.GetLoadedLoadContextWeakRefForTests("v3-test");
        Assert.NotNull(weak);
        Assert.Single(vm.ModpacksBrowser.BrowserSourceFilter.Providers);
        cached.KillProcess("a");
        Assert.Equal("a!", launch.KilledInstanceId);
        vm.NavigateToAccounts();
        Assert.True(vm.IsPluginPageView);
        Assert.True(await manager.SetPluginEnabledAsync("v3-test", false));
        Assert.True(vm.IsProfilesView);
        Assert.Empty(vm.ModpacksBrowser.BrowserSourceFilter.Providers);
        Assert.False(vm.Navigation.Navigate("v3/view?value=x"));
        cached.KillProcess("b");
        Assert.Equal("b", launch.KilledInstanceId);
        for (int i = 0; i < 8 && weak.IsAlive; i++)
        {
            Dispatcher.UIThread.RunJobs();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(weak.IsAlive);
        var dir = vm.PluginServices.TryGet<IPluginHost>()!.GetPluginDataDir("v3-test");
        File.Delete(Path.Combine(dir, "disposed"));
        File.WriteAllText(Path.Combine(dir, "fail"), "");
        await manager.SetPluginEnabledAsync("v3-test", true);
        Assert.Equal("True", File.ReadAllText(Path.Combine(dir, "disposed")));
        Assert.Empty(vm.ModpacksBrowser.BrowserSourceFilter.Providers);
        vm.NavigateToAccounts();
        Assert.True(vm.IsAccountsView);
        cached.KillProcess("c");
        Assert.Equal("c", launch.KilledInstanceId);
    }

    [AvaloniaFact]
    public void LegacyRegistryWritesRestoreEarlierOwnersAndRejectLateRegistrations()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var a = new PluginLifecycleScope("a");
        using var b = new PluginLifecycleScope("b");
        var first = Scoped(vm, a).GetRequiredService<PluginServiceRegistry>();
        var second = Scoped(vm, b).GetRequiredService<PluginServiceRegistry>();
        vm.PluginServices.Register("base");
        first.Register("a");
        second.RegisterFactory(() => "b");
        Assert.Equal("b", first.TryGet<string>());
        second.Clear();
        Assert.Equal("a", vm.PluginServices.TryGet<string>());
        second.Register(typeof(string), "second");
        a.Dispose();
        Assert.Equal("second", second.TryGet<string>());
        Assert.Throws<ObjectDisposedException>(() => first.Register("late"));
        b.Dispose();
        Assert.Equal("base", vm.PluginServices.TryGet<string>());
    }

    [AvaloniaFact]
    public void FailedMiddlewareCannotRepeatACompletedCall()
    {
        using var scope = new PluginLifecycleScope("one");
        var registry = new PluginServiceRegistry();
        var original = new FakeLaunchService();
        var launch = registry.RegisterPipeline<ILaunchService>(original);
        registry.Middleware(scope).Intercept<ILaunchService>((_, next) => { next(); return next(); });
        Assert.Throws<InvalidOperationException>(() => launch.KillProcess("one"));
        Assert.Equal(1, original.KillCalls);
        scope.Dispose();
        launch.KillProcess("two");
        Assert.Equal(2, original.KillCalls);
    }

    [AvaloniaFact]
    public async Task MiddlewareAffectsExistingConsumersAndRollsBackOutOfOrder()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var a = new PluginLifecycleScope("a");
        using var b = new PluginLifecycleScope("b");
        var host = Scoped(vm, a);
        var sandbox = Scoped(vm, b, false);
        Assert.Null(sandbox.GetService<IPluginServiceMiddleware>());
        Assert.Null(sandbox.GetService<IPluginContentRegistry>());
        var first = host.GetRequiredService<IPluginServiceMiddleware>();
        var second = Scoped(vm, b).GetRequiredService<IPluginServiceMiddleware>();
        var trace = new List<string>();
        first.Intercept<ILaunchService>((call, next) =>
        {
            if (call.Method.Name != nameof(ILaunchService.ResolveJavaForDisplayAsync)) return next();
            trace.Add("inner");
            return Task.FromResult<string?>(call.Arguments[0]?.ToString());
        });
        second.Intercept<ILaunchService>((call, next) =>
        {
            if (call.Method.Name != nameof(ILaunchService.ResolveJavaForDisplayAsync)) return next();
            trace.Add("outer");
            call.Arguments[0] = "changed";
            var value = next();
            trace.Add("return");
            return value;
        }, 20);
        Assert.Equal("changed", await vm.Launch.ResolveJavaForEditorAsync("1.21"));
        Assert.Equal(["outer", "inner", "return"], trace);
        trace.Clear();
        first.Intercept<IAccountService>((call, next) => { trace.Add("account"); return next(); });
        first.Intercept<IInstanceService>((call, next) => { if (call.Method.Name == "GetInstances") trace.Add("profiles"); return next(); });
        first.Intercept<ILauncherThemeService>((call, next) => { trace.Add("theme"); return next(); });
        first.Intercept<IUpdateService>((call, next) => Task.FromResult(new UpdateCheckOutcome(UpdateCheckStatus.Available,
            new("9.0.0", "https://example.test", "", true))));
        first.Intercept<IPluginThemeService>((call, next) => call.Method.Name == "get_CurrentAccentHex" ? "override" : next());
        vm.RefreshState();
        vm.ThemeSettingsVm.ApplyCurrentTheme();
        await vm.CheckForUpdatesNowCommand.ExecuteAsync(null);
        Assert.True(vm.IsUpdateOpen);
        Assert.Contains("account", trace);
        Assert.Contains("profiles", trace);
        Assert.Contains("theme", trace);
        var theme = sandbox.GetRequiredService<IPluginThemeService>();
        Assert.Equal("override", theme.CurrentAccentHex);
        a.Dispose();
        Assert.NotEqual("override", theme.CurrentAccentHex);
        trace.Clear();
        Assert.Null(await vm.Launch.ResolveJavaForEditorAsync("1.21"));
        Assert.Equal(["outer", "return"], trace);
        b.Dispose();
        trace.Clear();
        Assert.Null(await vm.Launch.ResolveJavaForEditorAsync("1.21"));
        Assert.Empty(trace);
    }

    private sealed class Provider(string id) : IPluginContentProvider
    {
        public string Id => id;
        public string DisplayName => id.ToUpperInvariant();
        public List<int> Offsets { get; } = [];
        public CancellationToken LastToken { get; private set; }
        public TaskCompletionSource<PluginContentPage>? Pending { get; set; }
        public Task<PluginContentPage> SearchAsync(PluginContentQuery q, CancellationToken ct)
        {
            LastToken = ct;
            Offsets.Add(q.Offset);
            return Pending?.Task ?? Task.FromResult(new PluginContentPage([
                new($"{q.ProjectType}/{q.Offset}", "Demo", "Studio", "Demo description", ["1.21"], ["fabric"])], 2));
        }
        public Task<IReadOnlyList<PluginContentVersion>> GetVersionsAsync(string projectId, CancellationToken ct)
        {
            var pack = projectId.StartsWith("modpack/");
            return Task.FromResult<IReadOnlyList<PluginContentVersion>>([
                new("bad", "0", "../bad.jar", "https://example.test/", [], []),
                new("v1", "1", pack ? "demo.mrpack" : "demo.jar", "https://example.test/" + projectId,
                    ["1.21"], ["fabric"], pack ? null : Convert.ToHexString(SHA256.HashData(FakeModJarBytes))) ]);
        }
    }

    [AvaloniaFact]
    public async Task CustomSearchMergesSourcesPaginatesAndCancelsOnUnload()
    {
        using var data = new TempAppDataScope();
        var providers = new ContentProviders();
        using var a = new PluginLifecycleScope("a");
        using var b = new PluginLifecycleScope("b");
        var source = new Provider("one");
        providers.For(a).RegisterProvider(source);
        providers.For(b).RegisterProvider(new Provider("two"));
        Assert.Throws<InvalidOperationException>(() => providers.For(b).RegisterProvider(new Provider("ONE")));
        Assert.Throws<ArgumentException>(() => providers.For(a).RegisterProvider(new Provider("Modrinth")));
        var query = new CatalogQuery(ContentSource.All, "mod", "Relevance", "demo", "", [], "", [], "");
        var session = new CatalogSearchSession(query, null, (s, _, _) => Task.FromResult<CatalogPage?>(
            new([new() { ProjectId = "1", Source = s, Title = s.ToString() }], 1, 1)), providers);
        var first = await session.NextAsync([], true, TestContext.Current.CancellationToken);
        Assert.Equal(4, first.Hits.Count);
        Assert.Equal(2, first.Hits.Where(h => h.Origin != null).Select(h => h.ProjectId).Distinct().Count());
        var second = await session.NextAsync(first.Hits, false, TestContext.Current.CancellationToken);
        Assert.Equal(2, second.Hits.Count);
        Assert.Equal([0, 1], source.Offsets);
        Assert.False(session.HasMore);
        source.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new CatalogSearchSession(query with { Source = ContentSource.Plugin, ProviderId = "one" }, null, providers: providers)
            .NextAsync([], false, TestContext.Current.CancellationToken);
        a.Dispose();
        Assert.True(source.LastToken.IsCancellationRequested);
        Assert.Empty((await read).Hits);
        Assert.Equal("two", Assert.Single(providers.Sources).Id);
    }

    [AvaloniaFact]
    public async Task BrowserInstallsCustomPackAndModThroughStagedDownloadsAndRejectsStaleCards()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var scope = new PluginLifecycleScope("catalog");
        var host = Scoped(vm, scope);
        var middleware = host.GetRequiredService<IPluginServiceMiddleware>();
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry("modrinth.index.json").Open()))
            writer.Write("""{"name":"TestPack","dependencies":{"minecraft":"1.21","fabric-loader":"0.15"},"files":[]}""");
        using var http = new HttpClient(new ContentIntegrityTests.Handler(req => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(req.RequestUri!.AbsolutePath.Contains("modpack") ? archive.ToArray() : FakeModJarBytes)
        }));
        async Task<bool> Download(object?[] args)
        {
            await ResilientDownloadService.DownloadCoreAsync(http, (IReadOnlyList<string>)args[0]!, (string)args[1]!,
                (string?)args[3], (CancellationToken)args[5]!, maxRounds: 1);
            return true;
        }
        middleware.Intercept<ICatalogDownloadService>((c, _) => Download(c.Arguments));
        middleware.Intercept<ICatalogSearchService>((c, next) => ((CatalogQuery)c.Arguments[0]!).Source == ContentSource.Plugin
            ? next() : Task.FromResult<CatalogPage?>(new([], 0, 0)));
        var browser = vm.ModpacksBrowser;
        var provider = new Provider("demo");
        var registry = host.GetRequiredService<IPluginContentRegistry>();
        var handle = registry.RegisterProvider(provider);
        browser.SelectSource("demo");
        var card = Assert.Single(browser.Results);
        browser.SelectedProject = card;
        Assert.Equal("v1", Assert.Single(browser.FullProject!.Versions).Id);
        await browser.InstallCommand.ExecuteAsync(card);
        var instances = host.GetRequiredService<IInstanceService>();
        var target = Assert.Single(instances.GetInstances(), i => i.ModpackId == card.ProjectId);
        Assert.Equal(ContentSource.Plugin, target.ModpackSource);

        // Explicit version IDs selected in the details view supersede the browser's original filter.
        var selectedPack = Assert.Single(browser.FullProject!.Versions);
        var completed = new List<CatalogInstallation>();
        var explicitInstall = new CatalogInstallCoordinator(instances, null, () => "1.20.1", () => "modpack",
            _ => { }, () => { }, completed.Add, browser.Providers, browser.DownloadService,
            selectedLoaders: ["forge"]);
        await explicitInstall.InstallAsync(CatalogFirstPageCache.Snapshot(card), selectedPack, TestContext.Current.CancellationToken);
        Assert.Single(completed);
        Assert.Equal(2, instances.GetInstances().Count(i => i.ModpackId == card.ProjectId));

        browser.SelectedProject = null;
        browser.EnterInstanceContext(target, "mod", null, () => { }, reload: false);
        await browser.ReloadAsync(TestContext.Current.CancellationToken);
        var hit = CatalogFirstPageCache.Snapshot(Assert.Single(browser.Results));
        var profiles = new CatalogProfileSession(instances);
        await profiles.InstallAsync(hit, target, "mod", null, null, null, _ => { }, TestContext.Current.CancellationToken,
            providers: browser.Providers, downloads: browser.DownloadService);
        Assert.Equal(FakeModJarBytes, File.ReadAllBytes(Path.Combine(target.Path, "mods", "demo.jar")));
        Assert.True(ContentInstalledRegistry.IsMarkedInstalled(target.Path, ContentType.Mod, "", hit.ProjectId, ContentSource.Plugin));
        Assert.False(ContentInstalledRegistry.IsMarkedInstalled(target.Path, ContentType.Mod, "", hit.ProjectId));
        await profiles.RemoveAndCheckRemainingAsync(hit, target, "mod", null, ["demo.jar"]);
        Assert.False(File.Exists(Path.Combine(target.Path, "mods", "demo.jar")));
        Assert.Empty(ContentInstalledRegistry.LoadMap(target.Path));
        handle.Dispose();
        Assert.Empty(browser.BrowserSourceFilter.Providers);
        Assert.Empty(browser.Results);
        registry.RegisterProvider(provider);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => browser.Providers.VersionsAsync(hit, TestContext.Current.CancellationToken));
    }
}
