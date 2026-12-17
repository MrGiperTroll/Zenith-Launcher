using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public class NavigationHistoryLifetimeTests
{
    [AvaloniaFact]
    public async Task NavigatingFromEditInstanceToServerManager_DoesNotDisposeSharedEditInstanceVm()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var inst = await instances.CreateInstanceAsync("NavServerProfile", "1.21.1", "Fabric");
        Assert.NotNull(inst);

        using var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);

        mainVm.NavigateToEditInstance(inst!);
        Dispatcher.UIThread.RunJobs();

        var editVm = mainVm.Navigation.CurrentEditInstanceVm;
        Assert.NotNull(editVm);
        Assert.False(editVm!.IsDisposed);

        var serverVm = new ServerManagerViewModel(ZenithLauncher.Services.Instances.InstanceServerList.FilePath(inst!.Path));
        mainVm.NavigateToServerManager(serverVm, inst!, editVm);

        // Flush Background priority dispatcher queue where prevActiveEntry cleanup runs
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);

        Assert.Equal(LauncherNavPage.ServerManager, mainVm.Navigation.CurrentPage);
        Assert.Same(editVm, mainVm.Navigation.CurrentEditInstanceVm);
        Assert.False(editVm.IsDisposed);

        // Navigating away to Profiles and clearing pages must still dispose cleanly (no leak)
        mainVm.NavigateToProfiles();
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
        Assert.True(editVm.IsDisposed);
    }

    [AvaloniaFact]
    public async Task CloseEditInstanceCommand_GoForwardDoesNotReturnDisposedEditor()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var inst = await instances.CreateInstanceAsync("NavCloseForward", "1.21.1", "Fabric");
        Assert.NotNull(inst);

        using var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);
        mainVm.NavigateToEditInstance(inst!);
        Dispatcher.UIThread.RunJobs();

        var firstEditVm = mainVm.Navigation.CurrentEditInstanceVm;
        Assert.NotNull(firstEditVm);
        Assert.False(firstEditVm!.IsDisposed);

        await firstEditVm.CloseCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);

        Assert.Equal(LauncherNavPage.Profiles, mainVm.Navigation.CurrentPage);
        Assert.True(mainVm.Navigation.CanGoForward);

        mainVm.Navigation.GoForward();
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);

        Assert.Equal(LauncherNavPage.EditInstance, mainVm.Navigation.CurrentPage);
        var forwardEditVm = mainVm.Navigation.CurrentEditInstanceVm;
        Assert.NotNull(forwardEditVm);
        Assert.False(forwardEditVm!.IsDisposed);
    }
}
