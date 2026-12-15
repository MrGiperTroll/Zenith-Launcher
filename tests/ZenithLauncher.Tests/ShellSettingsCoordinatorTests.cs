using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Settings;
using ZenithLauncher.Services.Shell;

namespace ZenithLauncher.Tests;

public sealed class ShellSettingsCoordinatorTests
{
    [Fact]
    public void SynchronousFlushConsumesOnlyOnePendingCapture()
    {
        using var scope = new TempAppDataScope();
        var captures = 0;
        var queue = new LauncherConfigQueue(
            () => new LauncherConfigData { LauncherName = $"snapshot-{++captures}" },
            () => true, _ => { }, () => true, error => throw error);
        queue.SaveLauncherConfig();
        queue.SaveLauncherConfig();
        queue.FlushPendingConfigSave(syncToDisk: false);
        Assert.Equal(0, captures);
        queue.FlushPendingConfigSave();
        queue.FlushPendingConfigSave();
        Assert.Equal(1, captures);
        LauncherConfigData.ResetCacheForTests();
        Assert.Equal("snapshot-1", queue.Load()?.LauncherName);
    }

    [Fact]
    public async Task ReconcileUpdatesMetadataWithoutReplacingRunningProfile()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var persisted = await service.CreateInstanceAsync("Updated", "1.20.1");
        Assert.NotNull(persisted);
        var live = new InstanceModel { Id = persisted.Id, Name = "Old", IsRunning = true };
        ObservableCollection<InstanceModel> items = [new InstanceModel(), live];
        var sync = new ProfileSyncCoordinator(service, () => false);
        var selected = sync.Reconcile(items, () => persisted.Id, () => { });
        Assert.Same(live, Assert.Single(items));
        Assert.Same(live, selected);
        Assert.True(live.IsRunning);
        Assert.True(live.IsSelected);
        Assert.Equal("Updated", live.Name);
    }

    [Fact]
    public void RecommendedJavaSkipsMissingSlotsAndKeepsPriority()
    {
        using var scope = new TempAppDataScope();
        var first = Path.Combine(scope.Dir, "21");
        var second = Path.Combine(scope.Dir, "17");
        File.WriteAllText(first, "");
        File.WriteAllText(second, "");
        Assert.Equal(first, JavaSettings.RecommendedPath(Path.Combine(scope.Dir, "25"), first, second));
        Assert.False(JavaSettings.IsInvalid("java"));
    }

    [Fact]
    public async Task CleanupPreservesLauncherLogAndUnrelatedFiles()
    {
        using var scope = new TempAppDataScope();
        var dir = Directory.CreateDirectory(Path.Combine(scope.Dir, "logs", "nested"));
        var keep = Path.Combine(dir.FullName, "Launcher.LOG");
        var remove = Path.Combine(dir.FullName, "old.log");
        var outside = Path.Combine(scope.Dir, "outside.txt");
        foreach (var file in new[] { keep, remove, outside }) File.WriteAllBytes(file, [1, 2, 3]);
        Assert.Equal(3L, await SettingsMaintenance.ClearCacheAsync());
        Assert.True(File.Exists(keep));
        Assert.True(File.Exists(outside));
        Assert.False(File.Exists(remove));
    }
}
