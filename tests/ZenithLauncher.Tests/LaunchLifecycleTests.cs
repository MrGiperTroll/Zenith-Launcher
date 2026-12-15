using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public class LaunchLifecycleTests
{
    [AvaloniaFact]
    public async Task LateCancelledAttemptCannotClearOrKillItsReplacement()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("Reentry", "1.21"))!;
        var first = new TaskCompletionSource<BeforeLaunchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeLaunchService();
        var vm = new LaunchViewModel(fake, new FakeAccountService(), instances, new ConsoleViewModel())
        {
            GetSelectedInstance = () => profile,
            BeforeGameLaunchHook = (_, _) => { entered.TrySetResult(); return first.Task; }
        };
        var a = vm.LaunchOrCancelAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await vm.LaunchOrCancelAsync();
        vm.BeforeGameLaunchHook = null;
        var b = vm.LaunchOrCancelAsync();
        await fake.LaunchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        first.SetResult(BeforeLaunchResult.AllowedEmpty);
        await a;
        Assert.True(vm.IsLaunching && profile.IsLaunching && vm.IsInstanceLaunching(profile.Id));
        Assert.Equal(1, fake.KillCalls);
        await vm.LaunchOrCancelAsync();
        await b.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(vm.IsLaunching || profile.IsLaunching || vm.IsInstanceLaunching(profile.Id));
        Assert.True(fake.WasCancelled);
        Assert.Equal(2, fake.KillCalls);
    }

    private sealed class TrackedProcess(Action onDispose) : Process
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) onDispose();
        }
    }

    [AvaloniaFact]
    public async Task ImmediateExitBeforeSubscription_IsObservedOnceThenDisposed()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("QuickExit", "1.21"))!;
        var service = new LaunchService(instances);
        var events = new ConcurrentQueue<string>();
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new TrackedProcess(() => { events.Enqueue("disposed"); disposed.TrySetResult(); }) { StartInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 17") { CreateNoWindow = true } };
        service.GameLaunched += (_, _) =>
        {
            events.Enqueue("start");
            if (!process.WaitForExit(5000)) throw new TimeoutException();
        };
        service.GameExited += (_, code) => events.Enqueue($"exit {code}");
        service.StartMonitoredGameProcess(profile, new AccountModel(), process, Path.Combine(scope.Dir, "quick.log"), TestContext.Current.CancellationToken);
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "start", "exit 17", "disposed" }, events.ToArray());
        Assert.False(profile.IsRunning);
        Assert.Null(service.GetExitTask(process));
        service.KillProcess(profile.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShortcutPipe_RoundTripsShowOrLongUnicodeProfile(bool launch)
    {
        var name = "Zenith.Test." + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        string[] command = launch ? ["--launch", "Мой профиль 🏔 " + new string('А', 120)] : [];
        var connected = pipe.WaitForConnectionAsync(timeout.Token);
        var sender = Task.Run(() => Program.NotifyExistingInstance(command, name), timeout.Token);
        await connected;
        Assert.Equal(command, await Program.ReadCommandAsync(pipe, timeout.Token));
        Assert.True(await sender.WaitAsync(timeout.Token));
    }

    [AvaloniaFact]
    public async Task LaunchWithoutAccount_OpensAccountsInsteadOfCreatingOfflineSteve()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("NoAccount", "1.21.4"))!;
        var accounts = new FakeAccountService();
        foreach (var existing in accounts.GetAccounts())
            accounts.RemoveAccount(existing.Id);
        Assert.Empty(accounts.GetAccounts());

        var launch = new FakeLaunchService();
        bool accountsOpened = false;
        var vm = new LaunchViewModel(launch, accounts, instances, new ConsoleViewModel())
        {
            GetSelectedInstance = () => profile,
            OpenAccountsRequested = () => accountsOpened = true
        };

        bool started = await vm.LaunchGameWithArgsCoreAsync(null);
        Assert.False(started);
        Assert.True(accountsOpened);
        Assert.Empty(accounts.GetAccounts());
        Assert.Equal(0, launch.LaunchCalls);
        Assert.Equal(L10n.T("mw_status_account_required"), vm.StatusText);
    }

    [Fact]
    public void FormatStartupCrashMessage_IncludesErrorAndCrashLogPath()
    {
        var msg = App.FormatStartupCrashMessage(
            new InvalidOperationException("Corrupted theme dictionary"),
            @"C:\Users\Test\AppData\Roaming\.zenith\crash.log");

        Assert.Contains("Corrupted theme dictionary", msg);
        Assert.Contains(@"C:\Users\Test\AppData\Roaming\.zenith\crash.log", msg);
    }
}
