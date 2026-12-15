using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class InstanceAutoSyncTests
{
    [Fact]
    public void SyncFromDiskIfChanged_DetectsExternalFolderCreateAndDelete_AndUpdatesCollection()
    {
        using var scope = new TempAppDataScope();
        using var svc = new InstanceService();

        int changedCount = 0;
        svc.InstancesChanged += () => changedCount++;

        Assert.False(svc.SyncFromDiskIfChanged());
        Assert.Equal(0, changedCount);

        var externalDir = Path.Combine(scope.Dir, "instances", "ExternalProfile");
        Directory.CreateDirectory(externalDir);

        Assert.True(svc.SyncFromDiskIfChanged());
        Assert.Equal(1, changedCount);
        Assert.Contains(svc.GetInstances(), i => string.Equals(i.Name, "ExternalProfile", StringComparison.OrdinalIgnoreCase));

        // Second check without changes must be a no-op
        Assert.False(svc.SyncFromDiskIfChanged());
        Assert.Equal(1, changedCount);

        // External deletion must prune the profile on sync
        Directory.Delete(externalDir, recursive: true);

        Assert.True(svc.SyncFromDiskIfChanged());
        Assert.Equal(2, changedCount);
        Assert.DoesNotContain(svc.GetInstances(), i => string.Equals(i.Name, "ExternalProfile", StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task SyncInstancesFromService_InPlaceDiff_PreservesReferenceSelectionAndRuntimeFlags()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var initial = await instances.CreateInstanceAsync("Alpha", "1.20.1", "Fabric");
        Assert.NotNull(initial);

        var mainVm = new MainWindowViewModel(
            new FakeLaunchService(),
            instances,
            new FakeAccountService(),
            initializeDiscordRpc: false);
        try
        {
            Dispatcher.UIThread.RunJobs();

            var existingVmRef = mainVm.Instances.Single(i => i.Id == initial!.Id);
            mainVm.SelectedInstance = existingVmRef;
            existingVmRef.IsRunning = true;
            existingVmRef.IsLaunching = true;
            existingVmRef.HasLaunchedInCurrentSession = true;

            var externalDir = Path.Combine(scope.Dir, "instances", "BetaExternal");
            Directory.CreateDirectory(externalDir);

            Assert.True(instances.SyncFromDiskIfChanged());
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(2, mainVm.Instances.Count);
            var afterSyncRef = mainVm.Instances.Single(i => i.Id == initial!.Id);
            Assert.Same(existingVmRef, afterSyncRef);
            Assert.Same(existingVmRef, mainVm.SelectedInstance);
            Assert.True(afterSyncRef.IsRunning);
            Assert.True(afterSyncRef.IsLaunching);
            Assert.True(afterSyncRef.HasLaunchedInCurrentSession);
            Assert.Contains(mainVm.Instances, i => string.Equals(i.Name, "BetaExternal", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            mainVm.PluginsManager.Dispose();
            mainVm.PluginThemeService.Dispose();
            mainVm.Dispose();
        }
    }

    [Fact]
    public void BeginExternalMutationScope_SuppressesWatcherAndSync_IncludingNestedScopes()
    {
        using var scope = new TempAppDataScope();
        using var svc = new InstanceService();

        int changedCount = 0;
        svc.InstancesChanged += () => changedCount++;

        var externalDir = Path.Combine(scope.Dir, "instances", "ScopedModpack");

        using (var outer = svc.BeginExternalMutationScope())
        {
            using (var inner = svc.BeginExternalMutationScope())
            {
                Directory.CreateDirectory(externalDir);
                Assert.False(svc.SyncFromDiskIfChanged());
                Assert.Equal(0, changedCount);
            }

            // Outer scope is still active: sync must remain suppressed
            Assert.False(svc.SyncFromDiskIfChanged());
            Assert.Equal(0, changedCount);
        }

        // All scopes exited: sync now detects the created folder
        Assert.True(svc.SyncFromDiskIfChanged());
        Assert.Equal(1, changedCount);
        Assert.Contains(svc.GetInstances(), i => string.Equals(i.Name, "ScopedModpack", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InstanceService_Dispose_ReleasesWatcherHandles_ForCleanTempAppDataScopeCleanup()
    {
        string tempDir;
        using (var scope = new TempAppDataScope())
        {
            tempDir = scope.Dir;
            using (var svc = new InstanceService())
            {
                var inst = await svc.CreateInstanceAsync("DisposableProfile", "1.21.1", "Vanilla");
                Assert.NotNull(inst);
            }

            // Explicit delete before scope.Dispose() must succeed without lingering watcher handles
            Directory.Delete(tempDir, recursive: true);
            Assert.False(Directory.Exists(tempDir));
        }

        Assert.False(Directory.Exists(tempDir));
    }
}
