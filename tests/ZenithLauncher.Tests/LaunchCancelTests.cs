using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Components;

namespace ZenithLauncher.Tests;

public class LaunchCancelTests
{
    [AvaloniaFact]
    public async Task ClickingLaunchButtonTwice_CancelsInFlightLaunchWithoutDisablingButton()
    {
        using var scope = new TempAppDataScope();
        var fakeLaunch = new FakeLaunchService();
        var fakeAccounts = new FakeAccountService();
        var instanceService = new InstanceService();

        var instance = await instanceService.CreateInstanceAsync("CancelTestPack", "1.21.4", "Vanilla");
        Assert.NotNull(instance);

        var vm = new MainWindowViewModel(fakeLaunch, instanceService, fakeAccounts, initializeDiscordRpc: false);
        vm.SelectedInstance = instance;

        var bar = new BottomLaunchBarControl
        {
            DataContext = vm
        };

        var window = new Window
        {
            Width = 900,
            Height = 140,
            Content = bar
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var launchBtn = bar.GetVisualDescendants()
                .OfType<Button>()
                .Single(b => ReferenceEquals(b.Command, vm.LaunchOrCancelCommand));

            Assert.True(launchBtn.IsEffectivelyEnabled);
            Assert.True(launchBtn.Command!.CanExecute(launchBtn.CommandParameter));

            // 1. First click starts async launch/download
            launchBtn.Command.Execute(launchBtn.CommandParameter);
            await fakeLaunch.LaunchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();

            // Critical regression check: button MUST stay enabled while IsLaunching == true
            Assert.True(vm.IsLaunching);
            Assert.True(vm.CanLaunchOrCancel);
            Assert.True(launchBtn.IsEnabled);
            Assert.True(launchBtn.IsEffectivelyEnabled);
            Assert.True(launchBtn.Command.CanExecute(launchBtn.CommandParameter));

            // 2. Second click cancels the active launch instead of being blocked or starting a duplicate
            launchBtn.Command.Execute(launchBtn.CommandParameter);
            await fakeLaunch.LaunchCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Let LaunchOrCancelAsync's finally block run on UI thread
            for (int i = 0; i < 20 && vm.IsLaunching; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(15);
            }
            Dispatcher.UIThread.RunJobs();

            Assert.True(fakeLaunch.WasCancelled);
            Assert.Equal(1, fakeLaunch.LaunchCalls);
            Assert.True(fakeLaunch.KillCalls >= 1);
            Assert.Equal(instance.Id, fakeLaunch.KilledInstanceId);
            Assert.False(vm.IsLaunching);
            Assert.False(vm.IsElyByErrorOpen);
            Assert.False(vm.IsInfoDialogOpen);
        }
        finally
        {
            window.Close();
        }
    }
}
