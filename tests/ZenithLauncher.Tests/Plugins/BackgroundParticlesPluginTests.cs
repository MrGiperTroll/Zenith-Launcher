using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests.Plugins;

public class BackgroundParticlesPluginTests
{
    [AvaloniaFact]
    public async Task EvenSettling_UsesTheSavedToggleAfterPluginReload()
    {
        using var scope = new TempAppDataScope();
        const string id = "background-particles";
        PluginHostFsOperations.SavePluginConfig(id, new()
        {
            ["particleType"] = System.Text.Json.JsonSerializer.SerializeToElement("Snow"),
            ["snowPhysicsEnabled"] = System.Text.Json.JsonSerializer.SerializeToElement(true)
        });
        using var instances = new InstanceService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(),
            initializeDiscordRpc: false, seedBundledPlugins: true);
        ToggleSwitch Toggle() => vm.PluginsManager.Plugins.Single(p => p.Id == id).CustomSettingsView!
            .GetVisualDescendants().OfType<ToggleSwitch>().Single(s => s.Name == "EvenSnowSettling");

        Dispatcher.UIThread.RunJobs();
        var toggle = Toggle();
        Assert.True(toggle.IsEnabled);
        Assert.False(toggle.IsChecked);
        toggle.IsChecked = true;
        Assert.True(PluginHostFsOperations.LoadPluginConfig(id)["snowEvenSettlingEnabled"].GetBoolean());
        await vm.PluginsManager.SetPluginEnabledAsync(id, false);
        await vm.PluginsManager.SetPluginEnabledAsync(id, true);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Toggle().IsChecked);
        Toggle().IsChecked = false;
        Assert.False(PluginHostFsOperations.LoadPluginConfig(id)["snowEvenSettlingEnabled"].GetBoolean());
    }

    [AvaloniaFact]
    public async Task BundledBackgroundParticles_AutoSeedsEnables_MountsWorkspaceOverlay_AndUnloadsCleanly()
    {
        using var scope = new TempAppDataScope();
        var bundledDir = Path.Combine(AppContext.BaseDirectory, "BundledPlugins");
        var pluginDll = Path.Combine(bundledDir, "background-particles", "BackgroundParticlesPlugin.dll");
        if (!File.Exists(pluginDll))
        {
            var srcDll = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..", "..",
                "BundledPluginSrc", "BackgroundParticlesPlugin", "bin", "Debug", "net10.0-windows",
                "BackgroundParticlesPlugin.dll"));
            Assert.True(File.Exists(srcDll), $"Expected built BackgroundParticlesPlugin.dll at {srcDll}");
            Directory.CreateDirectory(Path.GetDirectoryName(pluginDll)!);
            File.Copy(srcDll, pluginDll, overwrite: true);
        }

        using var instances = new InstanceService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false, seedBundledPlugins: true);
        Dispatcher.UIThread.RunJobs();

        var entry = vm.PluginsManager.Plugins.SingleOrDefault(p => p.Id == "background-particles");
        Assert.NotNull(entry);
        Assert.True(entry!.IsEnabled);
        Assert.True(entry.HasCustomSettingsView);
        Assert.NotNull(entry.CustomSettingsView);
        Assert.True(vm.HasPluginWorkspaceOverlays);
        Assert.False(vm.HasPluginOverlays);

        await vm.PluginsManager.SetPluginEnabledAsync("background-particles", false);
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.HasPluginWorkspaceOverlays);
        Assert.Null(entry.CustomSettingsView);
    }
}
