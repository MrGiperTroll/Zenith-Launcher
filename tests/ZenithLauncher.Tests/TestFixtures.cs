using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.Tests;

internal sealed class TempAppDataScope : IDisposable
{
    private readonly string? _previousOverride;
    public string Dir { get; }

    public TempAppDataScope()
    {
        _previousOverride = ZenithPaths.AppDataDirOverride;
        Dir = Path.Combine(Path.GetTempPath(), "ZenithTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        ZenithPaths.AppDataDirOverride = Dir;
        LauncherConfigData.ResetCacheForTests();
        L10n.ApplyDisplay("English");
    }

    public void Dispose()
    {
        LauncherLog.Flush();
        LauncherConfigData.ResetCacheForTests();
        ZenithPaths.AppDataDirOverride = _previousOverride;
        try
        {
            if (Directory.Exists(Dir))
                Directory.Delete(Dir, recursive: true);
        }
        catch
        {
            // Ignore transient file locks on cleanup
        }
    }
}

internal sealed class FakeLaunchService : ILaunchService
{
    public event Action<int>? ProgressChanged;
    public event Action<string>? CurrentFileChanged;
    public event Action<string>? LogReceived;
    public event Action<InstanceModel, string>? GameLaunched;
    public event Action<InstanceModel, int>? GameExited;

    public TaskCompletionSource<bool> LaunchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> LaunchCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int LaunchCalls { get; private set; }
    public int KillCalls { get; private set; }
    public string? KilledInstanceId { get; private set; }
    public bool WasCancelled { get; private set; }
    public bool CompleteImmediately { get; set; }
    public string? LastExtraGameArgs { get; private set; }
    public AccountModel? LastAccount { get; private set; }
    public IReadOnlyDictionary<string, string>? LastEnvVars { get; private set; }
    public IReadOnlyList<string>? LastExtraJvmArgs { get; private set; }

    public void EmitLog(string line) => LogReceived?.Invoke(line);
    public void EmitGameLaunched(InstanceModel instance, string accountType = "Offline") => GameLaunched?.Invoke(instance, accountType);
    public void EmitGameExited(InstanceModel instance, int exitCode) => GameExited?.Invoke(instance, exitCode);

    public async Task<Process?> LaunchAsync(
        InstanceModel instance,
        AccountModel account,
        string? extraGameArgs = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? extraJvmArgs = null,
        IReadOnlyDictionary<string, string>? envVars = null)
    {
        LaunchCalls++;
        LastAccount = account;
        LastExtraGameArgs = extraGameArgs;
        LastExtraJvmArgs = extraJvmArgs;
        LastEnvVars = envVars;
        ProgressChanged?.Invoke(25);
        CurrentFileChanged?.Invoke("client.jar");
        LogReceived?.Invoke("Preparing launch...");
        LaunchStarted.TrySetResult(true);

        if (CompleteImmediately)
        {
            LaunchCompleted.TrySetResult(true);
            return null;
        }

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return null;
        }
        catch (OperationCanceledException)
        {
            WasCancelled = true;
            throw;
        }
        finally
        {
            LaunchCompleted.TrySetResult(true);
        }
    }

    public void KillProcess(string instanceId)
    {
        KillCalls++;
        KilledInstanceId = instanceId;
    }

    public Task<bool> DownloadJavaRuntimeAsync(int major, string zenithRoot, bool forceRedownload = false, IProgress<double>? progress = null)
        => Task.FromResult(false);

    public Task<string?> ResolveJavaForDisplayAsync(string? instanceVersion)
        => Task.FromResult<string?>(null);

    public void SuppressUnusedEventWarnings()
    {
        _ = GameLaunched;
        _ = GameExited;
    }
}

internal sealed class FakeAccountService : IAccountService
{
    private string? _activeId = "acc-test";

    private readonly List<AccountModel> _accounts = new()
    {
        new AccountModel
        {
            Id = "acc-test",
            Username = "TestPlayer",
            Type = AccountType.Offline
        }
    };

    public IReadOnlyList<AccountModel> GetAccounts() => _accounts.ToList().AsReadOnly();
    public AccountModel? GetActiveAccount() => _accounts.FirstOrDefault(a => a.Id == _activeId) ?? _accounts.FirstOrDefault();
    public void SetActiveAccount(string accountId)
    {
        if (_accounts.Any(a => a.Id == accountId))
            _activeId = accountId;
    }

    public AccountModel AddOfflineAccount(string username)
    {
        var acc = new AccountModel
        {
            Id = "acc-" + Guid.NewGuid().ToString("N")[..8],
            Username = username,
            Type = AccountType.Offline,
            AccessToken = "offline_token"
        };
        _accounts.Add(acc);
        _activeId = acc.Id;
        return acc;
    }

    public Task<AccountModel> AddOfflineAccountAsync(string username) => Task.FromResult(AddOfflineAccount(username));
    public Task<AccountModel> AuthenticateMicrosoftAsync(CancellationToken ct = default) => Task.FromResult(_accounts[0]);
    public Task<AccountModel> AuthenticateElyByOAuthAsync(CancellationToken ct = default) => Task.FromResult(_accounts[0]);
    public Task<int> RefreshAllSessionsAsync(CancellationToken ct = default) => Task.FromResult(0);
    internal Func<string, Task<AccountModel?>>? RefreshOverride { get; set; }
    public Task<AccountModel?> EnsureSessionFreshAsync(string accountId, bool forceRefresh = false, CancellationToken ct = default) =>
        RefreshOverride?.Invoke(accountId) ?? Task.FromResult(_accounts.FirstOrDefault(a => a.Id == accountId));
    public void RemoveAccount(string accountId)
    {
        var match = _accounts.FirstOrDefault(a => a.Id == accountId);
        if (match != null)
        {
            _accounts.Remove(match);
            if (_activeId == accountId)
                _activeId = _accounts.FirstOrDefault()?.Id;
        }
    }
    public void ReorderAccounts(string sourceId, string targetId, bool dropAfter) { }
}
