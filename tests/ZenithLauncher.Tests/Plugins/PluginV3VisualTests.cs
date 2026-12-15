using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Plugins.Ui;
using ZenithLauncher.ViewModels;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.Models;
using ZenithLauncher.Views;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Tests.Plugins;

public class PluginV3VisualTests
{
    [AvaloniaFact]
    public void RetainedSettingsTabsAndModalUndoWhenHidden()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var scope = new PluginLifecycleScope("tabs");
        var window = new MainWindow { DataContext = vm };
        var motion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            window.Show();
            vm.NavigateToSettings();
            Dispatcher.UIThread.RunJobs();
            var service = vm.VisualPatchService.CreateScopedService(scope.PluginId, scope);
            service.RegisterVisualPatch(new()
            {
                TargetType = typeof(Border), Predicate = node => PluginSurface.GetTarget((Border)node) != null,
                Apply = ctx => ctx.AddClass(ctx.Target, "active-surface")
            });
            Border Find(string id) => window.GetVisualDescendants().OfType<Border>().Single(b => PluginSurface.GetTarget(b) == id);
            var game = Find("settings/game");
            var java = Find("settings/java");
            var modal = Find("modal/info");
            Assert.Contains("active-surface", game.Classes);
            Assert.DoesNotContain("active-surface", java.Classes);
            vm.LauncherSettingsVm.SwitchSettingsTab("Java");
            vm.IsInfoDialogOpen = true;
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain("active-surface", game.Classes);
            Assert.Contains("active-surface", java.Classes);
            Assert.Contains("active-surface", modal.Classes);
            vm.IsInfoDialogOpen = false;
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain("active-surface", modal.Classes);
            scope.Dispose();
            Assert.DoesNotContain("active-surface", java.Classes);
        }
        finally { window.Close(); ZenithMotion.SetEnabled(motion); }
    }

    [AvaloniaFact]
    public void LateNodesFlyoutsAndRecycledTemplatesAreReverted()
    {
        using var scope = new PluginLifecycleScope("observe");
        var patches = new PluginVisualPatchService();
        var panel = new StackPanel();
        var host = new Panel();
        var window = new Window { Content = host, Height = 180, Width = 260 };
        patches.MountScreen(host, LauncherScreenId.Settings, panel, null);
        patches.CreateScopedService(scope.PluginId, scope).RegisterVisualPatch(new()
        {
            TargetScreen = LauncherScreenId.Settings, TargetType = typeof(TextBlock),
            Predicate = node => node.DataContext is not "off",
            Apply = ctx => { ctx.AddClass(ctx.Target, "patched"); ctx.SetProperty(Control.OpacityProperty, 0.7); }
        });
        try
        {
            window.Show();
            var anchor = new Button();
            var label = new TextBlock();
            var popup = new Flyout { Content = label };
            panel.Children.Add(anchor);
            popup.ShowAt(anchor);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("patched", label.Classes);
            popup.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain("patched", label.Classes);
            var list = new ListBox { Height = 100, ItemsSource = Enumerable.Range(0, 400),
                ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<int>((i, _) => new TextBlock { Text = $"item{i}" }) };
            panel.Children.Add(list);
            Dispatcher.UIThread.RunJobs();
            list.ScrollIntoView(390);
            Dispatcher.UIThread.RunJobs();
            var row = list.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "item390");
            Assert.Equal(.7, row.Opacity);
            row.DataContext = "off";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, row.Opacity);
            row.DataContext = "on";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("patched", row.Classes);
            scope.Dispose();
            Assert.DoesNotContain("patched", row.Classes);
            Assert.Equal(1, row.Opacity);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task JsRulesAreDeclarativeAndFollowLiveBrushes()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        var file = Path.Combine(data.Dir, "visual.js");
        File.WriteAllText(file, """
            export const manifest = { id:'visual', name:'visual', version:'1.0.0' };
            export function register(api) {
                api.ui.patch({screen:'Settings',name:'Late',appendText:'note',addClass:'test'});
                api.theme.style({screen:'Settings',type:'TextBlock',foreground:'AccentBrush'});
                try { api.ui.patch({type:'System.Type',addClass:'x'}); }
                catch { api.config.set('invalid',true); }
            }
            """);
        vm.PluginsManager.TrustConfirmationHandler = _ => Task.FromResult(true);
        var root = new StackPanel();
        var window = new Window { Content = root };
        try
        {
            ZenithTheme.Apply(new LauncherConfigData());
            vm.VisualPatchService.ApplyVisualPatchesOnly(LauncherScreenId.Settings, root);
            window.Show();
            Assert.True(await vm.PluginsManager.InstallFromFileAsync(file));
            Assert.True(PluginHostFsOperations.LoadPluginConfig("visual")["invalid"].GetBoolean());
            var late = new StackPanel { Name = "Late" };
            var text = new TextBlock();
            root.Children.Add(late);
            root.Children.Add(text);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("note", Assert.IsType<TextBlock>(Assert.Single(late.Children)).Text);
            Assert.Contains("test", late.Classes);
            ZenithTheme.Apply(new LauncherConfigData { AccentColor = "#EF5500", SimpleAccentColor = "#EF5500" });
            Assert.Equal(vm.PluginThemeService.GetBrushHex("AccentBrush"), text.Foreground?.ToString()?.Replace("#ff", "#").ToUpperInvariant());
            Assert.True(await vm.PluginsManager.SetPluginEnabledAsync("visual", false));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(late.Children);
            Assert.DoesNotContain("test", late.Classes);
        }
        finally { window.Close(); ZenithTheme.Apply(new LauncherConfigData()); }
    }

    [AvaloniaFact]
    public void PluginSurface_InitialSyncWhenAlreadyAttached_AndNoDuplicateMountOnTargetToggle()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var scope = new PluginLifecycleScope("surface-sync");
        var surfaces = vm.VisualPatchService.CreateScopedSurfaces(scope);

        int countA = 0;
        int countB = 0;
        surfaces.RegisterInterceptor("custom/a", ctx =>
        {
            countA++;
            ctx.ReplaceContent(new TextBlock { Text = "A" });
        }, 0);
        surfaces.RegisterInterceptor("custom/b", ctx =>
        {
            countB++;
            ctx.ReplaceContent(new TextBlock { Text = "B" });
        }, 0);

        var original = new TextBlock { Text = "Orig" };
        var host = new Border { Child = original };
        var window = new Window { DataContext = vm, Content = host, Width = 200, Height = 120 };
        try
        {
            // Attach to visual tree BEFORE setting PluginSurface.Target
            window.Show();
            Dispatcher.UIThread.RunJobs();

            PluginSurface.SetTarget(host, "custom/a");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, countA);
            Assert.Equal("A", Assert.IsType<TextBlock>(host.Child).Text);

            // Toggle "a" -> null -> "b": must restore original and mount "b" exactly once without duplicate listeners
            PluginSurface.SetTarget(host, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(original, host.Child);

            PluginSurface.SetTarget(host, "custom/b");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, countB);
            Assert.Equal("B", Assert.IsType<TextBlock>(host.Child).Text);

            // Visibility toggle must also trigger exactly one mount refresh, not duplicates
            host.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Same(original, host.Child);

            host.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, countB);
            Assert.Equal("B", Assert.IsType<TextBlock>(host.Child).Text);
        }
        finally { window.Close(); }
    }
}
