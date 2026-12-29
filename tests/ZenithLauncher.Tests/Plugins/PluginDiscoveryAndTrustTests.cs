using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.ViewModels;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class PluginDiscoveryAndTrustTests
{
    [AvaloniaFact]
    public void DiscoveryIsolatesUnreadableAndOversizedScripts()
    {
        using var scope = new TempAppDataScope();
        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        var good = Path.Combine(ZenithPaths.PluginsDir, "good.js");
        File.WriteAllText(good, "export const manifest = { id: 'healthy-probe', name: 'Healthy', version: '1.0.0' };");
        var large = Path.Combine(ZenithPaths.PluginsDir, "oversize.js");
        using (var file = File.Create(large)) file.SetLength(JsPluginRuntime.MaxScriptBytes + 1L);
        var locked = Path.Combine(ZenithPaths.PluginsDir, "locked.js");
        using var lease = File.Open(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var runtime = new JsPluginRuntime();
        Assert.NotEmpty(runtime.ProbeMetadata(locked).ParseError!);
        Assert.NotEmpty(runtime.ProbeMetadata(large).ParseError!);
        using var manager = new PluginManager();
        manager.Initialize(CreateTestHost(new InstanceService(), new FakeAccountService()), seedBundledPlugins: false);
        manager.ReloadPlugins();
        Assert.Contains(manager.Plugins, p => p.Id == "healthy-probe");
    }

    [AvaloniaFact]
    public async Task DiscoveryLoadAndHotReload_UpdatesMetadataHooksAndContextMenuItems()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        using var manager = new PluginManager();
        manager.Initialize(CreateTestHost(instances, accounts));
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);

        var stagingDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "staging"));
        var pluginSource = Path.Combine(stagingDir.FullName, "sample-hello.js");
        File.WriteAllText(pluginSource, """
            export const manifest = {
                id: "sample-hello",
                name: "Sample Hello",
                version: "1.0.0",
                author: "Zenith QA",
                description: "Initial plugin"
            };
            export function register(api) {
                api.registerProfileAction({
                    id: "greet-v1",
                    title: "Greet Profile v1",
                    run: (inst) => api.ui.showToast("Hi " + inst.name)
                });
            }
            """);

        var installed = await manager.InstallFromFileAsync(pluginSource);
        Assert.True(installed);
        Assert.Single(manager.Plugins);

        var entry = manager.Plugins[0];
        Assert.Equal("sample-hello", entry.Id);
        Assert.Equal("Sample Hello", entry.Name);
        Assert.Equal("1.0.0", entry.Version);
        Assert.Equal("Zenith QA", entry.Author);
        Assert.True(entry.IsEnabled);
        Assert.Equal(PluginLoadStatus.Loaded, entry.Status);
        Assert.True(manager.HasProfileMenuItems);
        Assert.Single(manager.ProfileMenuItems);
        Assert.Equal("Greet Profile v1", manager.ProfileMenuItems[0].Title);

        // Hot-reload after modifying file content: trust invalidates, then re-confirm picks up updated script
        var installedPath = entry.SourcePath;
        File.WriteAllText(installedPath, """
            export const manifest = {
                id: "sample-hello",
                name: "Sample Hello Reloaded",
                version: "2.0.0",
                author: "Zenith QA",
                description: "Updated plugin"
            };
            export function register(api) {
                api.registerProfileAction({
                    id: "greet-v2",
                    title: "Greet Profile v2",
                    run: (inst) => api.ui.showToast("Reloaded " + inst.name)
                });
            }
            """);

        manager.ReloadPlugins();
        var invalidatedEntry = Assert.Single(manager.Plugins);
        Assert.True(invalidatedEntry.NeedsTrust);
        Assert.False(invalidatedEntry.IsEnabled);
        Assert.Equal(PluginLoadStatus.NeedsTrustConfirmation, invalidatedEntry.Status);
        Assert.False(manager.HasProfileMenuItems);

        var reEnabled = await manager.SetPluginEnabledAsync("sample-hello", true);
        Assert.True(reEnabled);
        var updatedEntry = Assert.Single(manager.Plugins);
        Assert.Equal("Sample Hello Reloaded", updatedEntry.Name);
        Assert.Equal("2.0.0", updatedEntry.Version);
        Assert.Equal(PluginLoadStatus.Loaded, updatedEntry.Status);
        Assert.Single(manager.ProfileMenuItems);
        Assert.Equal("Greet Profile v2", manager.ProfileMenuItems[0].Title);
    }

    [AvaloniaFact]
    public async Task TrustGate_BlocksExecutionUntilAcceptedAndHidesAccountTokens()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var activeAcc = accounts.GetActiveAccount()!;
        activeAcc.AccessToken = "secret-oauth-token-must-not-leak";
        activeAcc.RefreshToken = "secret-refresh-token";

        var escapedMarker = Path.Combine(ZenithPaths.PluginsDir, "untrusted-dropped", "marker.txt").Replace("\\", "\\\\");
        var markerPath = Path.Combine(ZenithPaths.PluginsDir, "untrusted-dropped", "marker.txt");
        Directory.CreateDirectory(ZenithPaths.PluginsDir);

        var droppedFile = Path.Combine(ZenithPaths.PluginsDir, "untrusted-dropped.js");
        File.WriteAllText(droppedFile, $$"""
            export const manifest = {
                id: "untrusted-dropped",
                name: "Untrusted Dropped",
                version: "1.0.0"
            };
            export function register(api) {
                const acc = api.account.getActive();
                const hasToken = acc && (acc.accessToken !== undefined || acc.AccessToken !== undefined || acc.refreshToken !== undefined);
                api.fs.writeText("{{escapedMarker}}", JSON.stringify({
                    username: acc ? acc.username : null,
                    accountType: acc ? acc.accountType : null,
                    hasToken
                }));
            }
            """);

        var prompts = new List<PluginTrustRequest>();
        bool trustAnswer = false;
        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = req =>
        {
            prompts.Add(req);
            return Task.FromResult(trustAnswer);
        };
        manager.Initialize(CreateTestHost(instances, accounts));

        // Discovery alone never executes untrusted code
        Assert.False(File.Exists(markerPath));
        var entry = Assert.Single(manager.Plugins);
        Assert.True(entry.NeedsTrust);
        Assert.False(entry.IsEnabled);

        // Declining trust refuses to load or run
        var enabledDeclined = await manager.SetPluginEnabledAsync(entry.Id, true);
        Assert.False(enabledDeclined);
        Assert.Single(prompts);
        Assert.False(prompts[0].IsHashChanged);
        Assert.False(File.Exists(markerPath));
        Assert.False(entry.IsEnabled);

        // InstallFromFileAsync decline must not copy file into plugins directory
        var stagingDeclined = Path.Combine(scope.Dir, "declined-install.js");
        File.WriteAllText(stagingDeclined, """export const manifest = { id: "declined-install", name: "Declined" };""");
        Assert.False(await manager.InstallFromFileAsync(stagingDeclined));
        Assert.False(File.Exists(Path.Combine(ZenithPaths.PluginsDir, "declined-install.js")));

        // Accepting trust enables, records SHA-256 in plugins_state.json, and exposes ONLY public account info
        trustAnswer = true;
        var enabledAccepted = await manager.SetPluginEnabledAsync(entry.Id, true);
        Assert.True(enabledAccepted);
        Assert.True(File.Exists(markerPath));

        var markerContent = File.ReadAllText(markerPath);
        Assert.Contains($"\"username\":\"{activeAcc.Username}\"", markerContent);
        Assert.Contains("\"accountType\":\"Offline\"", markerContent);
        Assert.Contains("\"hasToken\":false", markerContent);
        Assert.DoesNotContain("secret-oauth-token", markerContent);

        var stateJson = File.ReadAllText(ZenithPaths.PluginsStateFilePath);
        Assert.Contains("\"trustAccepted\": true", stateJson, StringComparison.OrdinalIgnoreCase);

        // Changing script content invalidates trust and flags IsHashChanged on re-enable
        File.AppendAllText(droppedFile, "\n// modified payload");
        manager.ReloadPlugins();
        var reloaded = Assert.Single(manager.Plugins);
        Assert.True(reloaded.NeedsTrust);
        Assert.False(reloaded.IsEnabled);

        prompts.Clear();
        await manager.SetPluginEnabledAsync(reloaded.Id, true);
        Assert.Single(prompts);
        Assert.True(prompts[0].IsHashChanged);
    }

    [AvaloniaFact]
    public async Task ManagedDotNetPlugin_ProbesPassivelyLoadsCustomViewExecutesHooksAndUnloadsCollectibly()
    {
        using var scope = new TempAppDataScope();
        var sampleDllSrc = EnsureSampleDotNetPluginBuilt();

        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var fakeLaunch = new FakeLaunchService();
        var toasts = new List<string>();
        var clipboard = new List<string>();

        var mainVm = new MainWindowViewModel(fakeLaunch, instances, accounts, initializeDiscordRpc: false);
        using var _ = mainVm.PluginsManager;
        mainVm.PluginsManager.TrustConfirmationHandler = req =>
        {
            mainVm.PluginTrustIsManagedDll = req.RuntimeKind == PluginRuntimeKind.ManagedDll;
            req.Completion.TrySetResult(false);
            return req.Completion.Task;
        };

        var host = CreateTestHost(instances, accounts, toasts: toasts, clipboardCopies: clipboard, managerForConfigSync: mainVm.PluginsManager);
        mainVm.PluginsManager.Initialize(host);

        // Place .dll in plugins directory before trust -> passive metadata probe MUST NOT load the assembly
        var destDll = Path.Combine(ZenithPaths.PluginsDir, "DotNetSamplePlugin.dll");
        File.Copy(sampleDllSrc, destDll, overwrite: true);

        mainVm.PluginsManager.ReloadPlugins();

        var entry = Assert.Single(mainVm.PluginsManager.Plugins);
        Assert.Equal("sample-dotnet-notes", entry.Id);
        Assert.Equal("Launch Summary (.NET Example)", entry.Name);
        Assert.Equal("1.0.0", entry.Version);
        Assert.Equal("ZenithLauncher", entry.Author);
        Assert.True(entry.IsManagedDll);
        Assert.Equal(".NET", entry.RuntimeLabel);
        Assert.False(entry.IsEnabled);
        Assert.True(entry.NeedsTrust);
        Assert.Equal(PluginLoadStatus.NeedsTrustConfirmation, entry.Status);
        Assert.Null(entry.CustomSettingsView);
        Assert.False(
            AppDomain.CurrentDomain.GetAssemblies().Any(a => string.Equals(a.GetName().Name, "DotNetSamplePlugin", StringComparison.Ordinal)),
            "Passive discovery must not load the plugin assembly into memory before trust.");

        // Approve trust + enable
        PluginTrustRequest? capturedRequest = null;
        mainVm.PluginsManager.TrustConfirmationHandler = req =>
        {
            capturedRequest = req;
            mainVm.PluginTrustIsManagedDll = req.RuntimeKind == PluginRuntimeKind.ManagedDll;
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };

        Assert.True(await mainVm.PluginsManager.SetPluginEnabledAsync(entry.Id, true));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        entry = Assert.Single(mainVm.PluginsManager.Plugins);

        Assert.NotNull(capturedRequest);
        Assert.Equal(PluginRuntimeKind.ManagedDll, capturedRequest!.RuntimeKind);
        Assert.True(mainVm.PluginTrustIsManagedDll);
        Assert.Equal(PluginLoadStatus.Loaded, entry.Status);
        Assert.NotNull(entry.CustomSettingsView);
        Assert.True(entry.HasCustomSettingsView);
        Assert.True(entry.HasSettings);
        Assert.Single(mainVm.PluginProfileActions);

        // Execute profile context action + before-launch hook
        var createdInst = await instances.CreateInstanceAsync("DotNetTestProfile", "1.21.4");
        Assert.NotNull(createdInst);
        mainVm.RefreshState();
        mainVm.SelectInstanceCommand.Execute(createdInst);

        mainVm.PluginProfileActions[0].ExecuteCommand.Execute(createdInst);
        Assert.Single(clipboard);
        Assert.Contains("DotNetTestProfile", clipboard[0], StringComparison.Ordinal);

        // Verify declarative setting updates reach the live .dll plugin instance
        var noteSetting = entry.Settings.First(s => s.Key == "noteLabel");
        noteSetting.StringValue = "Custom Launch Note";

        var launchResult = await mainVm.PluginsManager.InvokeBeforeGameLaunchAsync(createdInst!);
        Assert.False(launchResult.Cancelled);
        Assert.Contains(toasts, t => t.Contains("DotNetTestProfile", StringComparison.Ordinal) && t.Contains("Custom Launch Note", StringComparison.Ordinal));

        // Remove plugin: clears CustomSettingsView, disposes, unloads ALC, and deletes .dll cleanly without Windows file lock
        entry.RemoveCommand.Execute(null);
        Assert.Empty(mainVm.PluginsManager.Plugins);
        Assert.False(File.Exists(destDll), "Remove must delete the .dll cleanly without LoadFromAssemblyPath file lock.");
    }

    [AvaloniaFact]
    public async Task BatchMultiFileInstall_AndSimplifiedTrustModal_PreserveAllFilesAndDetails()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
        using var _ = mainVm.PluginsManager;

        var originalHandler = mainVm.PluginsManager.TrustConfirmationHandler!;
        var prompts = new List<(string Name, string Batch, bool DetailsDefaultExpanded, string RawPerms)>();
        int idx = 0;

        mainVm.PluginsManager.TrustConfirmationHandler = async req =>
        {
            var pending = originalHandler(req);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            idx++;
            prompts.Add((
                mainVm.PluginTrustName,
                mainVm.PluginTrustBatchDisplay,
                mainVm.IsPluginTrustDetailsExpanded,
                mainVm.PluginTrustRawPermissionsText));

            if (idx == 1)
            {
                Assert.True(mainVm.HasPluginTrustBatch);
                Assert.False(mainVm.IsPluginTrustDetailsExpanded);
                mainVm.TogglePluginTrustDetailsCommand.Execute(null);
                Assert.True(mainVm.IsPluginTrustDetailsExpanded);
            }

            if (idx == 3)
                mainVm.CancelPluginTrustCommand.Execute(null);
            else
                mainVm.ConfirmPluginTrustCommand.Execute(null);

            return await pending;
        };

        mainVm.PluginsManager.Initialize(CreateTestHost(instances, accounts, managerForConfigSync: mainVm.PluginsManager));

        var srcPaths = new List<string>();
        for (int i = 1; i <= 5; i++)
        {
            var path = Path.Combine(scope.Dir, $"batch_{i}.js");
            await File.WriteAllTextAsync(path, $$"""
                export const manifest = {
                    id: "batch-{{i}}",
                    name: "Batch Plugin {{i}}",
                    version: "1.0.{{i}}",
                    permissions: ["fs.instances", "network"]
                };
                """, TestContext.Current.CancellationToken);
            srcPaths.Add(path);
        }

        // Duplicate first file deliberately to verify deduplication without double prompt
        var withDuplicate = new List<string>(srcPaths) { srcPaths[0] };
        int approved = await mainVm.PluginsManager.InstallMultipleFromFilesAsync(withDuplicate);

        Assert.Equal(4, approved);
        Assert.Equal(5, prompts.Count);
        Assert.Equal("1 / 5", prompts[0].Batch);
        Assert.Equal("5 / 5", prompts[4].Batch);
        Assert.All(prompts, p => Assert.False(p.DetailsDefaultExpanded));
        Assert.All(prompts, p => Assert.Contains("fs.instances", p.RawPerms, StringComparison.Ordinal));
        Assert.Equal(4, mainVm.PluginsManager.Plugins.Count);
        Assert.DoesNotContain(mainVm.PluginsManager.Plugins, p => p.Id == "batch-3");
        Assert.Contains(mainVm.PluginsManager.Plugins, p => p.Id == "batch-4");
        Assert.Contains(mainVm.PluginsManager.Plugins, p => p.Id == "batch-5");
        Assert.Equal(4, mainVm.PluginsManager.LoadedPluginsCount);
    }

    [AvaloniaFact]
    public async Task PluginSystem_SubfolderDotNetDiscovery_IgnoresHelperDlls()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        var addonDir = Directory.CreateDirectory(Path.Combine(ZenithPaths.PluginsDir, "my-dotnet-addon"));

        // Non-PE helper bytes + real .NET dependency DLL without IZenithPlugin
        await File.WriteAllTextAsync(Path.Combine(addonDir.FullName, "native_helper.dll"), "not-a-pe", TestContext.Current.CancellationToken);
        var jintSource = Path.Combine(AppContext.BaseDirectory, "Jint.dll");
        if (File.Exists(jintSource))
            File.Copy(jintSource, Path.Combine(addonDir.FullName, "Jint.dll"), overwrite: true);

        // Plugin entry DLL inside subfolder paired with <name>.plugin.json sidecar
        var apiAssemblyPath = typeof(ZenithPluginAttribute).Assembly.Location;
        var entryDllPath = Path.Combine(addonDir.FullName, "MyAddonEntry.dll");
        File.Copy(apiAssemblyPath, entryDllPath, overwrite: true);
        await File.WriteAllTextAsync(
            Path.Combine(addonDir.FullName, "MyAddonEntry.plugin.json"),
            """{"id":"subfolder-addon","name":"Subfolder Addon","version":"2.3.4","author":"Tester"}""",
            TestContext.Current.CancellationToken);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(false);
        manager.Initialize(CreateTestHost(instances, accounts));

        var entry = Assert.Single(manager.Plugins);
        Assert.Equal("subfolder-addon", entry.Id);
        Assert.Equal("Subfolder Addon", entry.Name);
        Assert.Equal("2.3.4", entry.Version);
        Assert.Equal("Tester", entry.Author);
        Assert.Equal(PluginRuntimeKind.ManagedDll, entry.RuntimeKind);
        Assert.Equal(PluginLoadStatus.NeedsTrustConfirmation, entry.Status);
    }

    [Fact]
    public void PluginManager_SyncPluginsGuideFile_CreatesAndUpdatesByHash()
    {
        using var scope = new TempAppDataScope();
        var sourceGuide = Path.Combine(scope.Dir, "PLUGINS_AI_GUIDE.md");
        File.WriteAllText(sourceGuide, "# Guide v1\nInitial content");

        bool firstSync = PluginManager.SyncPluginsGuideFile(sourceGuide);
        Assert.True(firstSync);

        var destGuide = Path.Combine(ZenithPaths.PluginsDir, "PLUGINS_AI_GUIDE.md");
        Assert.True(File.Exists(destGuide));
        Assert.Equal("# Guide v1\nInitial content", File.ReadAllText(destGuide));

        // Identical hash must skip rewrite cleanly
        bool secondSync = PluginManager.SyncPluginsGuideFile(sourceGuide);
        Assert.False(secondSync);

        // Modified source must update user plugins copy
        File.WriteAllText(sourceGuide, "# Guide v2\nUpdated API contract");
        bool thirdSync = PluginManager.SyncPluginsGuideFile(sourceGuide);
        Assert.True(thirdSync);
        Assert.Equal("# Guide v2\nUpdated API contract", File.ReadAllText(destGuide));

        // Ensure .md files in PluginsDir are never discovered as plugins
        using var manager = new PluginManager();
        manager.Initialize(CreateTestHost(new InstanceService(), new FakeAccountService()));
        Assert.Empty(manager.Plugins);
    }

    [AvaloniaFact]
    public async Task PluginManager_FileSystemWatcher_AutoDiscoversDroppedPluginAndIgnoresNoise()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        using var manager = new PluginManager();
        manager.Initialize(CreateTestHost(instances, accounts));
        Assert.Empty(manager.Plugins);
        Assert.Equal(0, manager.WatcherReloadCount);

        // Manually drop a .js plugin directly into %AppData%\.zenith\plugins\
        var droppedPath = Path.Combine(ZenithPaths.PluginsDir, "manual-drop.js");
        File.WriteAllText(droppedPath, """
            export const manifest = {
                id: "manual-drop",
                name: "Manual Drop Plugin",
                version: "1.0.0"
            };
            export function register(api) {}
            """);

        await WaitUntilAsync(() => manager.Plugins.Any(p => p.Id == "manual-drop"));

        var entry = Assert.Single(manager.Plugins);
        Assert.Equal("Manual Drop Plugin", entry.Name);
        Assert.False(entry.IsEnabled);
        Assert.True(entry.NeedsTrust);
        Assert.Equal(PluginLoadStatus.NeedsTrustConfirmation, entry.Status);
        Assert.Equal(0, manager.LoadedPluginsCount);
        int reloadsAfterDrop = manager.WatcherReloadCount;
        Assert.True(reloadsAfterDrop >= 1);

        // Noise files (guide, temp/part files, plugin config.json, deep data folders) must not trigger reloads
        File.WriteAllText(Path.Combine(ZenithPaths.PluginsDir, "PLUGINS_AI_GUIDE.md"), "# Updated guide");
        File.WriteAllText(Path.Combine(ZenithPaths.PluginsDir, "staging.js.tmp"), "// temp");
        File.WriteAllText(Path.Combine(ZenithPaths.PluginsDir, "download.dll.part"), "part");
        var pluginDataDir = Directory.CreateDirectory(Path.Combine(ZenithPaths.PluginsDir, "manual-drop"));
        File.WriteAllText(Path.Combine(pluginDataDir.FullName, "config.json"), """{"enabled":true}""");
        var nestedDir = Directory.CreateDirectory(Path.Combine(pluginDataDir.FullName, "backups"));
        File.WriteAllText(Path.Combine(nestedDir.FullName, "world.zip"), "zip");

        for (int i = 0; i < 30; i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        Assert.Equal(reloadsAfterDrop, manager.WatcherReloadCount);

        // Deleting the manually dropped file removes it from the plugin list automatically
        File.Delete(droppedPath);
        await WaitUntilAsync(() => manager.Plugins.Count == 0);
        Assert.True(manager.WatcherReloadCount > reloadsAfterDrop);
    }

    [AvaloniaFact]
    public async Task OverlappingTrustRequests_KeepThemeSuspendBalanced_AndRestorePluginBrushes()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);

        var prevAccent = mainVm.PluginThemeService.CurrentAccentHex;
        try
        {
            mainVm.PluginThemeService.SetBrushes("test-plugin", new Dictionary<string, string>
            {
                ["AccentBrush"] = "#FF3366"
            });
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(
                Avalonia.Media.Color.Parse("#FF3366"),
                Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(Avalonia.Application.Current!.Resources["AccentBrush"]).Color);

            var handler = mainVm.PluginsManager.TrustConfirmationHandler!;
            var req1 = new PluginTrustRequest
            {
                PluginId = "p1",
                DisplayName = "Plugin 1",
                FileName = "p1.js",
                SourcePath = Path.Combine(scope.Dir, "p1.js"),
                FileHash = "hash1",
                RequestedPermissions = ["network"],
                Completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
            };
            var req2 = new PluginTrustRequest
            {
                PluginId = "p2",
                DisplayName = "Plugin 2",
                FileName = "p2.js",
                SourcePath = Path.Combine(scope.Dir, "p2.js"),
                FileHash = "hash2",
                RequestedPermissions = ["fs.instances"],
                Completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
            };

            var task1 = handler(req1);
            var task2 = handler(req2);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.False(await task1);
            Assert.True(mainVm.IsPluginTrustModalOpen);
            Assert.NotEqual(
                Avalonia.Media.Color.Parse("#FF3366"),
                Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(Avalonia.Application.Current!.Resources["AccentBrush"]).Color);

            mainVm.ConfirmPluginTrustCommand.Execute(null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.True(await task2);
            Assert.False(mainVm.IsPluginTrustModalOpen);
            Assert.Equal(
                Avalonia.Media.Color.Parse("#FF3366"),
                Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(Avalonia.Application.Current!.Resources["AccentBrush"]).Color);
        }
        finally
        {
            mainVm.PluginThemeService.RevertPlugin("test-plugin");
            ZenithLauncher.UI.Theming.ZenithTheme.Apply(new ZenithLauncher.Models.LauncherConfigData { AccentColor = prevAccent, SimpleAccentColor = prevAccent });
        }
    }
}
