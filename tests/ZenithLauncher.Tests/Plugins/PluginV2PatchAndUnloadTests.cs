using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests.Plugins;

public class PluginV2PatchAndUnloadTests
{
    [AvaloniaFact]
    public async Task ScreenInterceptorAndVisualPatch_SurviveMainWindowSyncPane_AndRevertCleanlyOnDisable()
    {
        using var scope = new TempAppDataScope();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), new InstanceService(), new FakeAccountService(), initializeDiscordRpc: false);
        var window = new MainWindow { DataContext = mainVm };
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var dllPath = EnsureV2TestPluginBuilt();
            mainVm.PluginsManager.TrustConfirmationHandler = req =>
            {
                req.Completion.TrySetResult(true);
                return req.Completion.Task;
            };

            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(dllPath));
            Dispatcher.UIThread.RunJobs();

            // Profiles static pane received visual patch (class + inserted child)
            var profilesPane = window.FindControl<Panel>("ProfilesPane")!;
            Assert.NotNull(FindControls<TextBlock>(profilesPane).FirstOrDefault(t => t.Name == "V2PatchedChild"));
            Assert.Contains(FindControls<Panel>(profilesPane), p => p.Classes.Contains("v2-patched"));

            // Navigating to lazy ModpacksPane applies screen interceptor wrapper
            mainVm.Navigation.NavigateToModpacks();
            Dispatcher.UIThread.RunJobs();

            var modpacksPane = window.FindControl<Panel>("ModpacksPane")!;
            Assert.NotNull(FindControls<Border>(modpacksPane).FirstOrDefault(b => b.Name == "V2InterceptorBanner"));

            // Navigate away -> SyncPane unmounts Modpacks -> navigate back -> interceptor reapplies
            mainVm.Navigation.NavigateToProfiles();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(modpacksPane.Children);

            mainVm.Navigation.NavigateToModpacks();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(FindControls<Border>(modpacksPane).FirstOrDefault(b => b.Name == "V2InterceptorBanner"));

            // Disable plugin while ModpacksPane is active -> interceptor wrapper & visual patch revert cleanly
            Assert.True(await mainVm.PluginsManager.SetPluginEnabledAsync("v2-test-plugin", false));
            Dispatcher.UIThread.RunJobs();

            Assert.Null(FindControls<Border>(modpacksPane).FirstOrDefault(b => b.Name == "V2InterceptorBanner"));
            Assert.Single(modpacksPane.Children);
            Assert.Null(FindControls<TextBlock>(profilesPane).FirstOrDefault(t => t.Name == "V2PatchedChild"));
            Assert.DoesNotContain(FindControls<Panel>(profilesPane), p => p.Classes.Contains("v2-patched"));
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            window.Close();
            mainVm.PluginsManager.Dispose();
            mainVm.PluginThemeService.Dispose();
            ZenithTheme.Apply(new LauncherConfigData());
        }
    }

    [AvaloniaFact]
    public async Task DotNetPluginUnload_CollectsAssemblyLoadContext_AfterModalPatchAndStyleUse()
    {
        using var scope = new TempAppDataScope();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), new InstanceService(), new FakeAccountService(), initializeDiscordRpc: false);
        var window = new MainWindow { DataContext = mainVm };
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var alcWeakRef = await ExercisePluginFeaturesAndDisableNoInlineAsync(mainVm);

            // Clear focus & close transient window content so Avalonia compositor drops prior control references
            window.FocusManager?.Focus(null);
            window.Close();
            mainVm.PluginsManager.Dispose();
            mainVm.PluginThemeService.Dispose();

            for (int i = 0; i < 12 && alcWeakRef.IsAlive; i++)
            {
                Dispatcher.UIThread.RunJobs();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            }

            Assert.False(alcWeakRef.IsAlive, "Collectible AssemblyLoadContext remained rooted after plugin unload.");
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            ZenithTheme.Apply(new LauncherConfigData());
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> ExercisePluginFeaturesAndDisableNoInlineAsync(MainWindowViewModel mainVm)
    {
        var dllPath = EnsureV2TestPluginBuilt();
        mainVm.PluginsManager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };

        Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(dllPath));
        mainVm.Navigation.NavigateToModpacks();
        Dispatcher.UIThread.RunJobs();

        var alcWeakRef = mainVm.PluginsManager.GetLoadedLoadContextWeakRefForTests("v2-test-plugin");
        Assert.NotNull(alcWeakRef);
        Assert.True(alcWeakRef!.IsAlive);

        var entry = Assert.Single(mainVm.PluginsManager.Plugins);
        entry.Settings.Single(s => s.Key == "triggerModalBtn").TriggerButtonCommand.Execute(null);
        await WaitUntilAsync(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return mainVm.PluginModals.IsOpen;
        });

        Assert.True(await mainVm.PluginsManager.SetPluginEnabledAsync("v2-test-plugin", false));
        Dispatcher.UIThread.RunJobs();

        return alcWeakRef;
    }
}
