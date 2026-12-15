using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;
using static ZenithLauncher.Tests.Plugins.PluginV3NavigationTests;

namespace ZenithLauncher.Tests.Plugins;

public class PluginV3CompositionTests
{
    [AvaloniaFact]
    public void ReleasedViewsIgnoreOldCallbacksAndRejectUpdates()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var scope = new PluginLifecycleScope("views");
        var ui = Scoped(vm, scope).GetRequiredService<IPluginUiBuilderService>();
        int calls = 0;
        var view = ui.Create(b => b.Button("click", () => calls++));
        var window = new Window { Content = view.Root };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var old = view.Root.GetVisualDescendants().OfType<Button>().Single();
            old.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.Update(b => b.Text("updated"));
            old.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, calls);
            scope.Dispose();
            Assert.Throws<ObjectDisposedException>(() => view.Update(b => b.Text("closed")));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CollectibleAlcDiesWithWindowAndOldControlsStillAlive()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var peer = new PluginLifecycleScope("peer");
        var window = new MainWindow { DataContext = vm };
        var motion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var (weak, button, list) = await MountAndUnload(vm, Scoped(vm, peer));
            AssertAlcCollected(weak);
            Assert.False(list.ItemTemplate!.Match("first"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.IsVisible);
            GC.KeepAlive(vm);
        }
        finally { window.Close(); ZenithMotion.SetEnabled(motion); }
    }

    [AvaloniaFact]
    public async Task FullyReplacedScreenRestoresOriginalAfterGcAndPluginUnload()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        var pane = new Panel();
        var window = new Window { Content = pane };
        try
        {
            window.Show();
            var alc = await InstallBuilderPlugin(vm);
            var original = MountSettings(vm, pane);
            Dispatcher.UIThread.RunJobs();
            var replacement = Assert.Single(pane.Children);
            var button = Assert.Single(replacement.GetVisualDescendants().OfType<Button>());
            Assert.Equal("Fixture settings", Assert.IsType<TextBlock>(button.Content).Text);

            // Only the mounted slot should own the detached original during replacement.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.True(await vm.PluginsManager.SetPluginEnabledAsync("v3-test", false));
            AssertAlcCollected(alc);
            Assert.True(original.TryGetTarget(out var restored));
            Assert.Same(restored, Assert.Single(pane.Children));
            Assert.Same(vm.LauncherSettingsVm, restored.DataContext);
            Assert.Null(replacement.Parent);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally
        {
            vm.VisualPatchService.UnmountScreen(LauncherScreenId.Settings);
            window.Close();
        }
    }

    private static void AssertAlcCollected(WeakReference alc)
    {
        for (var i = 0; i < 12 && alc.IsAlive; i++)
        {
            Dispatcher.UIThread.RunJobs();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(alc.IsAlive, "ALC retained by host after disabling the loaded builder plugin");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Control> MountSettings(MainWindowViewModel vm, Panel pane)
    {
        var original = new StackPanel { DataContext = vm.LauncherSettingsVm };
        vm.VisualPatchService.MountScreen(pane, LauncherScreenId.Settings, original, original.DataContext);
        return new(original);
    }

    private static async Task<WeakReference> InstallBuilderPlugin(MainWindowViewModel vm)
    {
        var manager = vm.PluginsManager;
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var dll = Path.Combine(PluginTestHelpers.FindZenithLauncherProjectDir(), "tests", "ZenithLauncher.Tests", "Fixtures",
            "V3TestPlugin", "bin", output.Parent!.Name, output.Name, "V3TestPlugin.dll");
        Assert.True(await manager.InstallFromFileAsync(dll));
        var weak = manager.GetLoadedLoadContextWeakRefForTests("v3-test")!;
        Assert.True(weak.IsAlive);
        return weak;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference, Button, ListBox)> MountAndUnload(MainWindowViewModel vm, IPluginHost peer)
    {
        var manager = vm.PluginsManager;
        var weak = await InstallBuilderPlugin(vm);
        var bus = peer.GetRequiredService<IPluginEventBus>();
        var commands = peer.GetRequiredService<IPluginCommandRegistry>();
        var instances = peer.GetRequiredService<IInstanceService>();
        Assert.Equal("check-v3", (await instances.CreateInstanceAsync("check", "1.21"))!.Name);
        await bus.PublishAsync("v3.change");
        Assert.Equal(1, (await bus.RequestAsync("v3.count")).GetInt32());
        Assert.True(vm.Navigation.Navigate("v3/builder"));
        Dispatcher.UIThread.RunJobs();
        var root = vm.ActivePluginSidebarContent!;
        var list = root.GetVisualDescendants().OfType<ListBox>().Single();
        var buttons = root.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("v3-live")).ToList();
        Assert.Equal(3, buttons.Count);
        var input = root.GetVisualDescendants().OfType<TextBox>().Single();
        input.Focus();
        input.Text = "Example";
        input.CaretIndex = 3;
        Dispatcher.UIThread.RunJobs();
        var button = buttons.Single(b => b.Content is TextBlock { Text: "Increment" });
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        buttons.First(b => b != button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Same(input, root.GetVisualDescendants().OfType<TextBox>().Single());
        Assert.Equal(3, input.CaretIndex);
        Assert.Contains(root.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Example 2");
        Assert.Equal(2, (await commands.ExecuteAsync("v3.clicks")).GetInt32());
        Assert.True(await manager.SetPluginEnabledAsync("v3-test", false));
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsProfilesView);
        Assert.Null(vm.ActivePluginSidebarContent);
        Assert.All(buttons, b => Assert.DoesNotContain("v3-live", b.Classes));
        Assert.Empty(commands.List());
        await Assert.ThrowsAsync<KeyNotFoundException>(() => bus.RequestAsync("v3.count"));
        Assert.Equal("after", (await instances.CreateInstanceAsync("after", "1.21"))!.Name);
        return (weak, button, list);
    }

    [AvaloniaFact]
    public async Task JsWidgetButtonStopsCallingRuntimeAfterDisable()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        var file = Path.Combine(data.Dir, "widget.js");
        File.WriteAllText(file, """
            export const manifest = {id:'widget',name:'widget',version:'1.0.0'};
            export function register(api) {
              api.ui.addHomeWidget({id:'card',blocks:[{type:'button',text:'go',onClick:()=>api.config.set('hit',true)}]});
            }
            """);
        vm.PluginsManager.TrustConfirmationHandler = _ => Task.FromResult(true);
        var window = new Window();
        try
        {
            Assert.True(await vm.PluginsManager.InstallFromFileAsync(file));
            var weak = vm.PluginsManager.GetJsInstanceWeakRefForTests("widget")!;
            Assert.True(weak.IsAlive);
            window.Content = Assert.Single(vm.PluginTopHomeWidgets).Content;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content is TextBlock { Text: "go" });
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await PluginTestHelpers.WaitUntilAsync(() => PluginHostFsOperations.LoadPluginConfig("widget").ContainsKey("hit"));
            Assert.True(await vm.PluginsManager.SetPluginEnabledAsync("widget", false));
            Assert.Empty(vm.PluginTopHomeWidgets);
            for (var i = 0; i < 10 && weak.IsAlive; i++)
            {
                Dispatcher.UIThread.RunJobs();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.False(weak.IsAlive);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally { window.Close(); }
    }
}
