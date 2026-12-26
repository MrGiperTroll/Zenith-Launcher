using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Launch;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Shell;
using ZenithLauncher.ViewModels;
using static ZenithLauncher.Tests.Plugins.PluginV3NavigationTests;
using static ZenithLauncher.PluginApi.PluginOperationKind;

namespace ZenithLauncher.Tests.Plugins;

public class PluginV3ExchangeTests
{
    [AvaloniaFact]
    public async Task RoundTripJsPromisesCommandConflictHotkeyAndUnload()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var scope = new PluginLifecycleScope("peer");
        var host = Scoped(vm, scope);
        var bus = host.GetRequiredService<IPluginEventBus>();
        var commands = host.GetRequiredService<IPluginCommandRegistry>();
        bus.Export("peer.echo", (msg, _) => Task.FromResult(JsonSerializer.SerializeToElement(msg.Sender + msg.Data.GetString())));
        string? received = null;
        bus.Subscribe("peer.event", (msg, _) => { received = msg.Data.GetString(); return Task.CompletedTask; });
        var path = Path.Combine(data.Dir, "exchange.js");
        File.WriteAllText(path, """
            export const manifest = { id:'exchange', name:'exchange', version:'1.0.0', permissions:['fs.instances'] };
            export function register(api) {
              let seen;
              api.bus.subscribe('js.set', (data, sender) => {seen = sender + data.x;});
              api.bus.export('js.get', async () => await api.bus.request('peer.echo', seen));
              api.commands.register('js.send', async (data, sender) => {
                await api.bus.publish('peer.event', sender + 'hi'); return {x:data};
              }, 'Ctrl+Shift+Y');
              api.hooks.before('ProfileCreate', c => {c.value += 'JS';});
              api.hooks.before('ProfileDelete', c => {c.cancel = true;});
              api.hooks.after('ProfileCreate', c => api.config.set('created', c.instanceId));
            }
            """);
        vm.PluginsManager.TrustConfirmationHandler = _ => Task.FromResult(true);
        Assert.True(await vm.PluginsManager.InstallFromFileAsync(path));
        Assert.Equal("exchange", Assert.Single(commands.List()).Owner);
        await bus.PublishAsync("js.set", JsonSerializer.SerializeToElement(new { x = 9 }));
        Assert.Equal("exchangepeer9", (await bus.RequestAsync("js.get")).GetString());
        Assert.Equal(7, (await commands.ExecuteAsync("JS.Send", JsonSerializer.SerializeToElement(7))).GetProperty("x").GetInt32());
        Assert.Equal("peerhi", received);
        var key = new KeyEventArgs { Key = Key.Y, KeyModifiers = KeyModifiers.Shift | KeyModifiers.Control };
        Assert.True(vm.PluginServices.Exchange.TryHotkey(key));
        await PluginTestHelpers.WaitUntilAsync(() => received == "hi");
        static Task<JsonElement> Handler(PluginMessage m, CancellationToken token) => Task.FromResult(m.Data);
        Assert.Throws<InvalidOperationException>(() => commands.Register("collision", Handler, "Shift+Ctrl+Y"));
        Assert.Throws<InvalidOperationException>(() => commands.Register("js.send", Handler));
        Assert.Throws<InvalidOperationException>(() => bus.Export("js.get", Handler));
        var svc = vm.PluginServices.TryGet<IInstanceService>()!;
        var profile = await svc.CreateInstanceAsync("Test", "1.21");
        Assert.Equal("TestJS", profile!.Name);
        Assert.Equal(profile.Id, PluginHostFsOperations.LoadPluginConfig("exchange")["created"].GetString());
        Assert.Throws<OperationCanceledException>(() => svc.DeleteInstance(profile.Id));
        Assert.True(await vm.PluginsManager.SetPluginEnabledAsync("exchange", false));
        Assert.False(vm.PluginServices.Exchange.TryHotkey(key));
        Assert.Empty(commands.List());
        await Assert.ThrowsAsync<KeyNotFoundException>(() => bus.RequestAsync("js.get"));
        commands.Register("js.send", Handler, "Ctrl+Shift+Y");
        svc.DeleteInstance(profile.Id);
        Assert.Empty(svc.GetInstances());
    }

    [Fact]
    public async Task UnloadCancelsInFlightRequestsAndDropsSubscriptions()
    {
        var hub = new PluginExchange();
        using var scope = new PluginLifecycleScope("a");
        using var peer = new PluginLifecycleScope("b");
        IPluginEventBus sender = new PluginExchange.Endpoint(hub, scope);
        IPluginEventBus receiver = new PluginExchange.Endpoint(hub, peer);
        receiver.Export("slow", async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return default; });
        int count = 0;
        receiver.Subscribe("changed", (_, _) => { count++; return Task.CompletedTask; });
        var token = TestContext.Current.CancellationToken;
        await sender.PublishAsync("changed", ct: token);
        var pending = sender.RequestAsync("slow", ct: token);
        peer.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await sender.PublishAsync("changed", ct: token);
        Assert.Equal(1, count);
        await Assert.ThrowsAsync<ArgumentException>(() => sender.PublishAsync("large", JsonSerializer.SerializeToElement(new string('x', 66000)), token));
    }

    [AvaloniaFact]
    public async Task CoreHooksSurroundCommittedChangesOnly()
    {
        using var data = new TempAppDataScope();
        using var scope = new PluginLifecycleScope("a");
        using var instances = new InstanceService();
        var accounts = new AccountService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts);
        var hooks = Scoped(vm, scope).GetRequiredService<IPluginOperationHooks>();
        var log = new List<PluginOperationKind>();
        foreach (var kind in Enum.GetValues<PluginOperationKind>()) hooks.After(kind, op => log.Add(op.Kind));
        hooks.Before(ProfileCreate, e => e.Value += "2");
        hooks.Before(ProfileCreate, e => e.Value += "1", 10);
        var profile = (await instances.CreateInstanceAsync("name", "1.21"))!;
        Assert.Equal("name12", profile.Name);
        var veto = hooks.Before(ProfileEdit, e => e.Cancel = true);
        profile.Group = "unsaved";
        Assert.Throws<OperationCanceledException>(() => instances.SaveInstance(profile));
        Assert.Empty(profile.Group);
        veto.Dispose();
        hooks.Before(ProfileEdit, e => e.Value = "group");
        instances.SaveInstance(profile);
        Assert.Equal("group", profile.Group);
        hooks.Before(ProfileClone, e => e.Value = "copy");
        using (var stage = new ProfileStage("source", "1.21", "Vanilla", ""))
            Assert.Equal("copy", stage.Publish(instances, default, profile.Id).Name);
        var a = accounts.AddOfflineAccount("one");
        var b = accounts.AddOfflineAccount("two");
        log.Clear();
        hooks.Before(AccountSwitch, e => e.Value = b.Id);
        accounts.SetActiveAccount(a.Id);
        Assert.Equal(b.Id, accounts.GetActiveAccount()!.Id);
        var config = new LauncherConfigQueue(() => new(), () => true, a => a(), () => true, ex => throw ex, vm.PluginServices.Operations);
        hooks.Before(ConfigSave, e => e.Value = "Deutsch");
        config.SaveLauncherConfig(true);
        Assert.Equal("Deutsch", config.Load()!.Language);
        hooks.Before(ConfigSave, e => e.Cancel = true);
        config.SaveLauncherConfig(true);
        var java = Path.Combine(data.Dir, "java.exe");
        File.WriteAllText(java, "");
        profile.JavaMode = "Custom";
        profile.CustomJavaPath = java;
        Assert.Equal(java, await JavaRuntimeService.ResolveLaunchJavaAsync(profile, null, 17, data.Dir, null, default));
        hooks.Before(JavaSelect, e => e.Cancel = true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => JavaRuntimeService.ResolveLaunchJavaAsync(profile, null, 17, data.Dir, null, default));
        Assert.Equal([AccountSwitch, ConfigSave, JavaSelect], log);
    }

    [AvaloniaFact]
    public async Task ModGraphAndPackHooksPreserveTargetsAndCanVetoDeletion()
    {
        using var data = new TempAppDataScope();
        using var scope = new PluginLifecycleScope("content");
        using var instances = new InstanceService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService());
        var hooks = Scoped(vm, scope).GetRequiredService<IPluginOperationHooks>();
        var log = new List<PluginOperationKind>();
        foreach (var kind in Enum.GetValues<PluginOperationKind>()) hooks.After(kind, op => log.Add(op.Kind));
        InstanceModel Pack(string name)
        {
            using var stage = new ProfileStage(name, "1.21", "Vanilla", "");
            stage.Profile.ModpackId = "pack";
            stage.PreparePack(instances);
            return stage.Publish(instances, default);
        }
        var profile = Pack("Pack");
        var update = Pack("Update");
        hooks.Before(ModInstall, e => e.Value = "new.jar");
        var hit = new CatalogHit { ProjectId = "test", ProjectType = "mod" };
        var selected = new ModrinthVersionDownload { FileUrl = "https://example.org/file", FileName = "old.jar" };
        Task<(ModInstallResult Result, ModrinthVersionDownload? Version, string Message)> Install() =>
            CatalogInstallCoordinator.InstallModGraphCoreAsync(hit, profile, selected, null, _ => { }, default,
                downloadOverride: (_, path, _) => { File.WriteAllBytes(path, [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00]); return Task.FromResult(true); });
        Assert.Equal(ModInstallStatus.Installed, (await Install()).Result.Status);
        Assert.True(File.Exists(Path.Combine(profile.Path, "mods", "new.jar")));
        hooks.Before(ModUpdate, e => e.Cancel = true);
        Assert.Equal(ModInstallStatus.Cancelled, (await Install()).Result.Status);
        hooks.Before(ModDelete, e => e.Value = "backup");
        Assert.True(CatalogProfileSession.DeleteContent(profile, hit, "mod", ""));
        Assert.Single(Directory.GetFiles(Path.Combine(profile.Path, ".zenith_backups", "mods")));
        var veto = hooks.Before(ModpackDelete, e => e.Cancel = true);
        Assert.Throws<OperationCanceledException>(() => instances.DeleteInstance(update.Id));
        Assert.True(Directory.Exists(update.Path));
        veto.Dispose();
        instances.DeleteInstance(update.Id);
        Assert.Equal([ProfileCreate, ModpackInstall, ProfileCreate, ModpackUpdate, ModInstall, ModDelete, ProfileDelete, ModpackDelete], log);
    }
}
