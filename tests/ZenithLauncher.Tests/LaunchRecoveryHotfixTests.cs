using System.IO.Compression;
using System.Net;
using System.Text;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Launch;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public class LaunchRecoveryHotfixTests
{
    [Fact]
    public async Task PreparedFabricFallsBackOn503()
    {
        using var scope = new TempAppDataScope();
        using var job = new Preparation(false, _ => { }).Enter();
        var profile = new InstanceModel { LoaderType = "Fabric", Version = "1.20.1", LoaderVersion = "Latest (Auto)" };
        Preparation.Remember(profile, "fabric-loader-0.16.1-1.20.1");
        using var client = new HttpClient(new ContentIntegrityTests.Handler(_ => new(HttpStatusCode.ServiceUnavailable)));
        await job.DetectOfflineAsync(profile, TestContext.Current.CancellationToken, client);
        Assert.True(job.Offline);
        Assert.Equal("fabric-loader-0.16.1-1.20.1", Preparation.LocalTarget(profile));
    }

    [Fact]
    public void ZipWithIntactDirectoryAndDamagedPayloadIsRejected()
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "mod.jar");
        var bytes = Encoding.ASCII.GetBytes("distinctive module payload");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var entry = zip.CreateEntry("test.class", CompressionLevel.NoCompression).Open()) entry.Write(bytes);
        Assert.True(ResilientDownloadService.IsReadableJar(path));
        var data = File.ReadAllBytes(path);
        var offset = data.AsSpan().IndexOf(bytes);
        Assert.True(offset >= 0);
        data[offset] ^= 3;
        File.WriteAllBytes(path, data);
        Assert.False(ResilientDownloadService.IsReadableJar(path));
    }

    [Fact]
    public void LauncherLogRetriesALockedFileWithoutReordering()
    {
        using var scope = new TempAppDataScope();
        LauncherLog.Flush();
        var path = Path.Combine(scope.Dir, "launcher.log");
        using (File.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            LauncherLog.Info("locked-first-sentinel");
            LauncherLog.Flush();
            LauncherLog.Info("locked-second-sentinel");
        }
        LauncherLog.Flush();
        var text = File.ReadAllText(path);
        var first = text.IndexOf("locked-first-sentinel", StringComparison.Ordinal);
        Assert.True(first >= 0 && first < text.IndexOf("locked-second-sentinel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DownloadErrorsDoNotLeakQueryOrExceptionPayload()
    {
        using var scope = new TempAppDataScope();
        const string secret = "private-query-sentinel";
        using var client = new HttpClient(new ContentIntegrityTests.Handler(_ => throw new HttpRequestException(secret)));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            ResilientDownloadService.DownloadCoreAsync(client, ["https://example.test/a?key=" + secret],
                Path.Combine(scope.Dir, "download"), null, TestContext.Current.CancellationToken, maxRounds: 1));
        LauncherLog.Flush();
        Assert.DoesNotContain(secret, File.ReadAllText(Path.Combine(scope.Dir, "launcher.log")));
        Assert.DoesNotContain(secret, error.ToString());
    }

    [Fact]
    public void ExitingTheNewerGameRestoresTheOlderGame()
    {
        DiscordPresenceService.GameStarted("A", "Alpha", "1.20", "offline");
        try
        {
            DiscordPresenceService.GameStarted("B", "Beta", "1.21", "offline");
            Assert.Equal("B", DiscordPresenceService.ActiveGameId);
            DiscordPresenceService.GameEnded("B");
            DiscordPresenceService.SetBrowsingProfiles();
            Assert.Equal("A", DiscordPresenceService.ActiveGameId);
        }
        finally { DiscordPresenceService.GameEnded("B"); DiscordPresenceService.GameEnded("A"); }
        Assert.Null(DiscordPresenceService.ActiveGameId);
    }

    [Fact]
    public async Task OfflineAccountPreflightOnlyRequiresInjectorForEly()
    {
        using var scope = new TempAppDataScope();
        using var job = new Preparation(true, _ => { }).Enter();
        var ct = TestContext.Current.CancellationToken;
        await LaunchService.CheckOfflineAccountAsync(AccountType.Offline, scope.Dir, ct);
        await LaunchService.CheckOfflineAccountAsync(AccountType.Microsoft, scope.Dir, ct);
        await Assert.ThrowsAsync<FileNotFoundException>(() => LaunchService.CheckOfflineAccountAsync(AccountType.ElyBy, scope.Dir, ct));
        File.WriteAllText(Path.Combine(scope.Dir, "authlib-injector.jar"), "damaged");
        await Assert.ThrowsAsync<FileNotFoundException>(() => LaunchService.CheckOfflineAccountAsync(AccountType.ElyBy, scope.Dir, ct));
    }

    [Fact]
    public async Task ProfileIndexCommitsWhenSecondaryMirrorIsLocked()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("Mirror", "1.21", "Vanilla");
        Assert.NotNull(profile);
        var mirror = Path.Combine(profile.Path, "instance.json");
        using (File.Open(mirror, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read))
        {
            profile.Group = "persisted-group-test";
            instances.SaveInstance(profile);
        }
        Assert.Contains("persisted-group-test", File.ReadAllText(Path.Combine(scope.Dir, "instances.json")));
        instances.SaveInstance(profile);
        Assert.Contains("persisted-group-test", File.ReadAllText(mirror));
    }

    [Fact]
    public async Task FailedPrimarySaveRestoresLiveObjectBeforeLaterSelectionSave()
    {
        using var scope = new TempAppDataScope();
        var index = Path.Combine(scope.Dir, "instances.json");
        string id;
        using (var instances = new InstanceService())
        {
            var profile = await instances.CreateInstanceAsync("PrimaryLocked", "1.21", "Vanilla");
            Assert.NotNull(profile);
            id = profile.Id;
            var original = profile.Group;
            Assert.Same(profile, instances.GetInstances().Single());
            using (File.Open(index, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                profile.Group = "must-not-persist";
                var failure = Record.Exception(() => instances.SaveInstance(profile));
                Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
                Assert.Equal(original, profile.Group);
            }
            instances.SetSelectedInstance(id);
        }
        using var reopened = new InstanceService();
        Assert.DoesNotContain("must-not-persist", File.ReadAllText(index));
        Assert.NotEqual("must-not-persist", reopened.GetInstances().Single(i => i.Id == id).Group);
    }

    [Fact]
    public void RetiredLogRootCannotBlockOrLeakIntoNewRoot()
    {
        using var old = new TempAppDataScope();
        LauncherLog.Flush();
        var oldPath = Path.Combine(old.Dir, "launcher.log");
        using (File.Open(oldPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            LauncherLog.Info("private-old-root-record");
            LauncherLog.Flush();
            using var next = new TempAppDataScope();
            LauncherLog.Info("new-root-record");
            LauncherLog.Flush();
            var text = File.ReadAllText(Path.Combine(next.Dir, "launcher.log"));
            Assert.Contains("new-root-record", text);
            Assert.DoesNotContain("private-old-root-record", text);
        }
    }

    [Fact]
    public async Task StartupReconcilesSecondaryMirrorWithoutRewritingIndex()
    {
        using var scope = new TempAppDataScope();
        string mirror;
        using (var instances = new InstanceService())
        {
            var profile = await instances.CreateInstanceAsync("MirrorRetry", "1.21", "Vanilla");
            Assert.NotNull(profile);
            // CreateInstance persists the index; SaveInstance materializes the secondary mirror.
            instances.SaveInstance(profile);
            mirror = Path.Combine(profile.Path, "instance.json");
            using (File.Open(mirror, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                profile.Group = "startup-reconciled-group";
                instances.SaveInstance(profile);
            }
            Assert.DoesNotContain("startup-reconciled-group", File.ReadAllText(mirror));
        }
        var index = Path.Combine(scope.Dir, "instances.json");
        var before = File.ReadAllBytes(index);
        using var restarted = new InstanceService();
        Assert.Equal(before, File.ReadAllBytes(index));
        Assert.Contains("startup-reconciled-group", File.ReadAllText(mirror));
    }

    [Fact]
    public async Task StartupCreatesMissingDiscoveryMirrorFromIndex()
    {
        using var scope = new TempAppDataScope();
        string mirror;
        using (var instances = new InstanceService())
        {
            var profile = await instances.CreateInstanceAsync("MirrorMissing", "1.21", "Vanilla");
            Assert.NotNull(profile);
            instances.SaveInstance(profile);
            mirror = Path.Combine(profile.Path, "instance.json");
            File.Delete(mirror);
        }
        var index = Path.Combine(scope.Dir, "instances.json");
        var before = File.ReadAllBytes(index);
        using var restarted = new InstanceService();
        Assert.Equal(before, File.ReadAllBytes(index));
        Assert.Contains("MirrorMissing", File.ReadAllText(mirror));
    }

    [Fact]
    public void LauncherLogReportsOverflowAfterLockedFileRecovers()
    {
        using var scope = new TempAppDataScope();
        LauncherLog.Flush();
        var path = Path.Combine(scope.Dir, "launcher.log");
        using (File.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            LauncherLog.Info("retry-before-overflow");
            LauncherLog.Flush();
            for (var i = 0; i < 2100; i++) LauncherLog.Info("flood");
        }
        LauncherLog.Flush();
        var text = File.ReadAllText(path);
        Assert.Contains("retry-before-overflow", text);
        Assert.Matches(@"Dropped [1-9][0-9]* launcher log entries during overflow", text);
    }

    [AvaloniaFact]
    public async Task RemovedAccountCannotStartGameAfterPendingRefresh()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var selected = await instances.CreateInstanceAsync("RefreshRace", "1.21", "Vanilla");
        var accounts = new FakeAccountService();
        var account = accounts.GetActiveAccount()!;
        account.Type = AccountType.Microsoft;
        account.RefreshToken = "synthetic";
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource<AccountModel?>(TaskCreationOptions.RunContinuationsAsynchronously);
        accounts.RefreshOverride = _ => { started.SetResult(); return resume.Task; };
        var launch = new FakeLaunchService { CompleteImmediately = true };
        var vm = new LaunchViewModel(launch, accounts, instances, new ConsoleViewModel())
        { GetSelectedInstance = () => selected, IsStartupRefreshCompleted = () => false };
        var result = vm.LaunchGameWithArgsCoreAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        accounts.RemoveAccount(account.Id);
        resume.SetResult(null);
        Assert.False(await result);
        Assert.Equal(0, launch.LaunchCalls);
    }
}
