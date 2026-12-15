using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Plugins.Ui;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests.Plugins;

public class PluginV3NavigationTests
{
    internal static IPluginHost Scoped(MainWindowViewModel vm, PluginLifecycleScope scope, bool trusted = true) =>
        new PluginScopedHost(scope.PluginId, (PluginHostBridge)vm.PluginServices.TryGet<IPluginHost>()!,
            (_, _) => true, (_, _, _, _) => { }, isFullTrust: trusted, scope: scope);

    [AvaloniaFact]
    public void RedirectCancelHistoryAndUnloadAreAtomic()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var scope = new PluginLifecycleScope("v3");
        Assert.Null(Scoped(vm, scope, false).GetService<IPluginNavigationService>());
        var nav = Scoped(vm, scope).GetRequiredService<IPluginNavigationService>();
        var visited = new List<string>();
        nav.RegisterRoute("example/post", "Post", route => new TextBlock { Text = route.Parameters["q"] });
        Assert.Throws<InvalidOperationException>(() => nav.RegisterRoute("/Settings", "test", _ => new Panel()));
        nav.OnAfterNavigate(n => visited.Add(n.To.Path));
        nav.OnBeforeNavigate(n =>
        {
            if (n.To.Path == "accounts") n.RedirectTo = "zenith://example/post?q=A%26B+1";
            if (n.To.Path == "createprofile") n.RedirectTo = "createprofile";
        });
        vm.NavigateToAccounts();
        Assert.Equal("A&B 1", Assert.IsType<TextBlock>(vm.ActivePluginSidebarContent).Text);
        Assert.False(nav.Navigate("createprofile"));
        Assert.False(nav.Navigate("missing"));
        Assert.True(nav.Navigate("settings?tab=Java"));
        Assert.True(vm.LauncherSettingsVm.IsSettingsTabJava);
        var veto = nav.OnBeforeNavigate(n => n.Cancel = true, 1);
        vm.GoBack();
        Assert.True(vm.IsSettingsView);
        Assert.False(vm.Navigation.CanGoForward);
        veto.Dispose();
        vm.GoBack();
        Assert.Equal("A&B 1", Assert.IsType<TextBlock>(vm.ActivePluginSidebarContent).Text);
        scope.Dispose();
        Assert.True(vm.IsProfilesView);
        Assert.Null(vm.ActivePluginSidebarContent);
        Assert.False(vm.Navigation.Navigate("example/post?q=ab"));
        vm.NavigateToAccounts();
        Assert.True(vm.IsAccountsView);
        Assert.Equal(["example/post", "settings", "example/post"], visited);
    }

    [AvaloniaFact]
    public void MountedTabAndModalRecoverOriginalControlsAcrossLayerRemoval()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        var window = new MainWindow { DataContext = vm };
        var motion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            window.Show();
            vm.NavigateToSettings();
            vm.IsInfoDialogOpen = true;
            Dispatcher.UIThread.RunJobs();
            Border Find(string key) => window.GetVisualDescendants().OfType<Border>().Single(b => PluginSurface.GetTarget(b) == key);
            var tab = Find("settings/game");
            var modal = Find("modal/info");
            var original = tab.Child;
            var card = modal.Child;
            using var first = new PluginLifecycleScope("a");
            using var second = new PluginLifecycleScope("b");
            var a = Scoped(vm, first).GetRequiredService<IPluginSurfaceService>();
            var b = Scoped(vm, second).GetRequiredService<IPluginSurfaceService>();
            int live = 0;
            a.RegisterInterceptor("settings/game", c =>
            {
                c.WrapContent(inner => new Border { Child = inner });
                live++;
                c.OnRevert(() => live--);
            });
            b.RegisterInterceptor("settings/game", c => c.AddOverlay(new TextBlock()));
            a.RegisterInterceptor("modal/info", c => c.ReplaceContent(new Button()));
            Assert.Equal(1, live);
            Assert.IsType<Button>(modal.Child);
            first.Dispose();
            Assert.Equal(0, live);
            Assert.Same(card, modal.Child);
            Assert.IsType<Panel>(tab.Child);
            second.Dispose();
            Assert.Same(original, tab.Child);
            Assert.True(vm.IsInfoDialogOpen);
        }
        finally { window.Close(); ZenithMotion.SetEnabled(motion); }
    }
}
