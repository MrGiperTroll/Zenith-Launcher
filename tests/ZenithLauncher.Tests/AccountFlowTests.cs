using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels.Components;
using ZenithLauncher.ViewModels.Pages;
using ZenithLauncher.Views;
using Result = ZenithLauncher.Services.MicrosoftAuthService.MsAuthResult;

namespace ZenithLauncher.Tests;

public class AccountFlowTests
{
    private sealed class SignIn : IMicrosoftSignIn
    {
        internal int BrowserCalls;
        internal int Renewals;
        internal TaskCompletionSource<Result> Browser = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken LastToken;
        public Task<Result> AuthenticateAsync(CancellationToken ct)
        {
            BrowserCalls++;
            LastToken = ct;
            return Browser.Task;
        }
        public Task<Result> RefreshAsync(string refreshToken, CancellationToken ct)
        {
            Renewals++;
            return Task.FromResult(new Result("Alex", "1", "renewed", "stub"));
        }
    }

    [AvaloniaFact]
    public async Task SecondMicrosoftAccountRequiresBrowserWhileStartupIsSilent()
    {
        using var scope = new TempAppDataScope();
        var auth = new SignIn();
        var service = new AccountService(auth);
        auth.Browser.SetResult(new("Alex", "1", "first", "stub"));
        var first = await service.AuthenticateMicrosoftAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, await service.RefreshAllSessionsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, auth.BrowserCalls);
        Assert.Equal(first.Id, service.GetActiveAccount()?.Id);
        auth.Browser = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var vm = new AccountsViewModel(service);
        var messages = new List<string>();
        vm.OnStatusMessage = messages.Add;
        var add = vm.LoginMicrosoftAsync();
        Assert.True(vm.IsAccountsBusy);
        Assert.Equal(2, auth.BrowserCalls);
        Assert.Equal(1, auth.Renewals);
        Assert.Equal(L10n.T("acc_status_ms_signing"), Assert.Single(messages));
        await vm.LoginMicrosoftAsync();
        await vm.LoginElyByAsync();
        Assert.Equal(2, auth.BrowserCalls);
        auth.Browser.SetResult(new("Steve", "2", "second", "stub2"));
        await add;
        Assert.False(vm.IsAccountsBusy);
        Assert.Equal(2, service.GetAccounts().Count);
        Assert.Equal("Steve", vm.ActiveAccountName);
        Assert.Equal(L10n.T("acc_status_ms_added"), messages[^1]);
    }

    [AvaloniaFact]
    public async Task CancelKeepsGateUntilProviderReturnsAndIgnoresLateSuccess()
    {
        using var scope = new TempAppDataScope();
        var auth = new SignIn();
        var service = new AccountService(auth);
        using var vm = new AccountsViewModel(service);
        var add = vm.LoginMicrosoftAsync();
        vm.CancelAuth();
        Assert.True(auth.LastToken.IsCancellationRequested);
        Assert.True(vm.IsAccountsBusy);
        auth.Browser.SetResult(new("Late", "3", "test", "test"));
        await add;
        Assert.False(vm.IsAccountsBusy);
        Assert.Empty(vm.AuthErrorText);
        Assert.DoesNotContain(service.GetAccounts(), a => a.Username == "Late");
    }

    [AvaloniaFact]
    public async Task FailedLoginReleasesGateAndOfflineAdditionSignalsBusy()
    {
        using var scope = new TempAppDataScope();
        var auth = new SignIn();
        using var vm = new AccountsViewModel(new AccountService(auth));
        var states = new List<bool>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.IsAccountsBusy)) states.Add(vm.IsAccountsBusy); };
        var login = vm.LoginMicrosoftAsync();
        auth.Browser.SetException(new InvalidOperationException("Account does not own Minecraft: Java Edition."));
        await login;
        Assert.Equal(string.Format(L10n.T("acc_status_ms_failed"), "Account does not own Minecraft: Java Edition."), vm.AuthErrorText);
        vm.NewOfflineUsername = "OfflineUser";
        await vm.AddOfflineAccountAsync();
        Assert.Equal(new[] { true, false, true, false }, states);
        Assert.Equal("OfflineUser", vm.ActiveAccountName);
    }

    [AvaloniaFact]
    public async Task WatchdogOperationCanceledResetsSilentlyWithoutErrorBanner()
    {
        using var scope = new TempAppDataScope();
        var auth = new SignIn();
        using var vm = new AccountsViewModel(new AccountService(auth));
        var messages = new List<string>();
        vm.OnStatusMessage = messages.Add;

        var login = vm.LoginMicrosoftAsync();
        Assert.True(vm.IsAccountsBusy);
        Assert.False(auth.LastToken.IsCancellationRequested);

        // Simulate BrowserCloseWatchdog cancelling its local linked phaseCts
        auth.Browser.SetException(new OperationCanceledException("Microsoft sign-in was cancelled."));
        await login;

        Assert.False(vm.IsAccountsBusy);
        Assert.Empty(vm.AuthErrorText);
        Assert.Equal(L10n.T("acc_status_cancelled"), messages[^1]);
    }

    [Fact]
    public async Task LoopbackListenerReturns404ForStrayRequestsAndWaitsForValidState()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var listeningReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var waitTask = LoopbackCodeListener.WaitForCallbackAsync(
            port,
            expectedState: "expected_state_123",
            successHtml: "<html><body>OK</body></html>",
            onListening: () => listeningReady.TrySetResult(),
            cts.Token);

        await listeningReady.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        using var http = new HttpClient();

        // 1. Stray request with wrong state -> 404, listener keeps waiting.
        using var wrongState = await http.GetAsync($"http://127.0.0.1:{port}/auth/callback?code=bad&state=wrong", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, wrongState.StatusCode);

        // 2. Stray request with missing state -> 404, listener keeps waiting.
        using var missingState = await http.GetAsync($"http://127.0.0.1:{port}/auth/callback?code=bad", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missingState.StatusCode);

        // 3. Valid callback -> 200 OK and returns expected code.
        using var valid = await http.GetAsync($"http://127.0.0.1:{port}/auth/callback?code=good_code_456&state=expected_state_123", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);

        var query = await waitTask;
        Assert.Equal("good_code_456", query["code"]);
        Assert.Equal("expected_state_123", query["state"]);
    }

    [Fact]
    public void BrowserCloseWatchdogTreatsEarlyStopWhenFoundAsSuccess()
    {
        // EnumWindows returns false when callback returns false to stop early after finding a window.
        Assert.True(BrowserCloseWatchdog.EvaluateEnumWindowsResult(enumOk: false, found: true, out var failedFound));
        Assert.False(failedFound);

        // True with found=false means enumeration completed and no browser window was open.
        Assert.False(BrowserCloseWatchdog.EvaluateEnumWindowsResult(enumOk: true, found: false, out var failedNone));
        Assert.False(failedNone);

        // False with found=false means EnumWindows genuinely failed (fail-open).
        Assert.False(BrowserCloseWatchdog.EvaluateEnumWindowsResult(enumOk: false, found: false, out var failedError));
        Assert.True(failedError);
    }

    [Fact]
    public async Task BrowserCloseWatchdogCancelsAfterBrowserDisappears()
    {
        using var cts = new CancellationTokenSource();
        int step = 0;
        var watchdog = BrowserCloseWatchdog.RunAsync(
            cts,
            probe: () =>
            {
                step++;
                // First probe sees browser open; next two probes see all browser windows closed.
                return step == 1 ? (true, false) : (false, false);
            },
            initialDelayMs: 5,
            steadyDelayMs: 5);

        await watchdog.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(cts.IsCancellationRequested);
        Assert.True(step >= 3);
    }

    [Fact]
    public async Task BrowserCloseWatchdogDoesNotCancelWhenBrowserNeverSeen()
    {
        using var cts = new CancellationTokenSource();
        var reachedThreshold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int probes = 0;

        var watchdog = BrowserCloseWatchdog.RunAsync(
            cts,
            probe: () =>
            {
                if (++probes >= 25)
                    reachedThreshold.TrySetResult();
                return (false, false);
            },
            initialDelayMs: 2,
            steadyDelayMs: 2);

        await reachedThreshold.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(cts.IsCancellationRequested);

        cts.Cancel();
        await watchdog.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [AvaloniaFact]
    public async Task HttpTimeoutSetsAuthErrorTextWhileCancelShowsStatusInsideAccountsView()
    {
        using var scope = new TempAppDataScope();
        var auth = new SignIn();
        using var vm = new AccountsViewModel(new AccountService(auth));

        var view = new AccountsView { DataContext = vm };
        var window = new Window { Width = 900, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            // 1. HttpClient timeout must populate AuthErrorText (not be swallowed as user cancel)
            var timeoutLogin = vm.LoginMicrosoftAsync();
            auth.Browser.SetException(new TaskCanceledException("Request timed out", new TimeoutException()));
            await timeoutLogin;
            Dispatcher.UIThread.RunJobs();

            Assert.False(vm.IsAccountsBusy);
            Assert.Equal(L10n.T("acc_status_conn_unreachable"), vm.AuthErrorText);
            Assert.Empty(vm.AuthStatusText);

            // 2. Watchdog/user cancellation must clear AuthErrorText and show AuthStatusText inside AccountsView
            auth.Browser = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelLogin = vm.LoginMicrosoftAsync();
            auth.Browser.SetException(new OperationCanceledException("Microsoft sign-in was cancelled."));
            await cancelLogin;
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(vm.AuthErrorText);
            Assert.Equal(L10n.T("acc_status_cancelled"), vm.AuthStatusText);
            var statusBlock = view.GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(tb => string.Equals(tb.Text, L10n.T("acc_status_cancelled"), StringComparison.Ordinal));
            Assert.True(statusBlock.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PreLaunchRefreshesExpiredOrPendingSessionAndPersistsTokenExpiry()
    {
        using var scope = new TempAppDataScope();
        var auth = new SignIn();
        var service = new AccountService(auth);
        var initialExpiry = DateTimeOffset.UtcNow.AddHours(6);
        auth.Browser.SetResult(new Result("Alex", "1", "tok-initial", "refresh-1", initialExpiry));
        var created = await service.AuthenticateMicrosoftAsync(TestContext.Current.CancellationToken);
        Assert.Equal(initialExpiry, created.AccessTokenExpiresAtUtc);

        // Reload from disk verifies AccessTokenExpiresAtUtc persistence
        var reloaded = new AccountService(auth);
        var active = reloaded.GetActiveAccount();
        Assert.NotNull(active);
        Assert.Equal(initialExpiry, active.AccessTokenExpiresAtUtc);

        // 1. Valid future token + completed background refresh -> no refresh call before launch
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("SessionTest", "1.21.4"))!;
        var fakeLaunch = new FakeLaunchService { CompleteImmediately = true };
        bool refreshDone = true;
        var launchVm = new LaunchViewModel(fakeLaunch, reloaded, instances, new ConsoleViewModel())
        {
            GetSelectedInstance = () => profile,
            IsStartupRefreshCompleted = () => refreshDone
        };

        Assert.True(await launchVm.LaunchGameWithArgsCoreAsync(null));
        Assert.Equal(0, auth.Renewals);
        Assert.Equal("tok-initial", fakeLaunch.LastAccount?.AccessToken);

        // 2. Pending background refresh forces session refresh before launch
        refreshDone = false;
        Assert.True(await launchVm.LaunchGameWithArgsCoreAsync(null));
        Assert.Equal(1, auth.Renewals);
        Assert.Equal("renewed", fakeLaunch.LastAccount?.AccessToken);

        // 3. Expired token also refreshes before launch even when background refresh is done
        refreshDone = true;
        // Seed a genuine expired session via the public sign-in path, then reload from disk.
        // Returned accounts are snapshots: mutating one must never change the stored token.
        auth.Browser = new(TaskCreationOptions.RunContinuationsAsynchronously);
        auth.Browser.SetResult(new Result("Alex", "1", "stale-token", "refresh-expired", DateTimeOffset.UtcNow.AddMinutes(-5)));
        await reloaded.AuthenticateMicrosoftAsync(TestContext.Current.CancellationToken);
        var service2 = new AccountService(auth);
        Assert.True(service2.GetActiveAccount()!.IsSessionExpiredOrExpiring());
        var launchVm2 = new LaunchViewModel(fakeLaunch, service2, instances, new ConsoleViewModel())
        {
            GetSelectedInstance = () => profile,
            IsStartupRefreshCompleted = () => true
        };
        Assert.True(await launchVm2.LaunchGameWithArgsCoreAsync(null));
        Assert.Equal(2, auth.Renewals);
        Assert.Equal("renewed", fakeLaunch.LastAccount?.AccessToken);
    }
}
