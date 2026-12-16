using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels.Pages;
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
}
