using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class ProfilePersistenceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditorCanSaveAfterWatcherReload(bool asyncSave)
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var editor = (await service.CreateInstanceAsync("Original", "1.21.4", "Vanilla"))!;
        Directory.CreateDirectory(Path.Combine(scope.Dir, "instances", "Another"));
        Assert.True(service.SyncFromDiskIfChanged());
        editor.RamMb = 6789;
        if (asyncSave) await service.SaveInstanceAsync(editor);
        else service.SaveInstance(editor);
        var mirror = File.ReadAllText(Path.Combine(editor.Path, "instance.json"));
        Assert.Equal(6789, JsonSerializer.Deserialize(mirror, LauncherJsonContext.Default.InstanceModel)!.RamMb);
        using var reopened = new InstanceService();
        Assert.Equal(6789, Assert.Single(reopened.GetInstances(), i => i.Id == editor.Id).RamMb);
        Assert.Equal(2, reopened.GetInstances().Count);
    }

    [Fact]
    public async Task LockedFileKeepsProfileRegistered()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var profile = (await service.CreateInstanceAsync("Locked", "1.21.4", "Vanilla"))!;
        bool notified = false;
        service.InstanceDeleted += _ => notified = true;
        using var held = File.Create(Path.Combine(profile.Path, "busy.dat"));
        var error = await Record.ExceptionAsync(() => service.DeleteInstanceAsync(profile.Id));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.True(File.Exists(Path.Combine(profile.Path, "busy.dat")));
        Assert.False(notified);
        Assert.Equal(profile.Id, Assert.Single(service.GetInstances()).Id);
        using var reopened = new InstanceService();
        Assert.Equal(profile.Id, Assert.Single(reopened.GetInstances()).Id);
    }

    [Fact]
    public async Task IndexFailureDoesNotReportDeletion()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var profile = (await service.CreateInstanceAsync("BusyIndex", "1.21.4", "Vanilla"))!;
        bool notified = false;
        service.InstanceDeleted += _ => notified = true;
        var sentinel = Path.Combine(profile.Path, "important.txt");
        File.WriteAllText(sentinel, "keep");
        using var held = File.OpenRead(Path.Combine(scope.Dir, "instances.json"));
        var error = await Record.ExceptionAsync(() => service.DeleteInstanceAsync(profile.Id));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.False(notified);
        Assert.Equal(profile.Id, service.GetSelectedInstance()?.Id);
        Assert.Equal("keep", File.ReadAllText(sentinel));
        Assert.Empty(Directory.GetDirectories(scope.Dir, ".deleting-*"));
    }

    [Theory]
    [InlineData("options.txt")]
    [InlineData("mods/test.jar")]
    public async Task IncompleteArchiveCannotReplacePreviousExport(string name)
    {
        using var scope = new TempAppDataScope();
        var profile = new InstanceModel { Path = Path.Combine(scope.Dir, "profile") };
        Directory.CreateDirectory(Path.Combine(profile.Path, "mods"));
        var target = Path.Combine(scope.Dir, "pack.zip");
        File.WriteAllText(target, "previous");
        using (File.Create(Path.Combine(profile.Path, name)))
            await Assert.ThrowsAnyAsync<IOException>(() => InstanceExportService.ExportAsync(profile, "generic", target, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("previous", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(scope.Dir, "*.tmp"));
        await InstanceExportService.ExportAsync(profile, "generic", target, cancellationToken: TestContext.Current.CancellationToken);
        using var zip = ZipFile.OpenRead(target);
        Assert.NotNull(zip.GetEntry(name));
    }

    [AvaloniaFact]
    public void BackgroundFlushCannotConsumeNewerUiDebounce()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), service, new FakeAccountService(), initializeDiscordRpc: false);
        vm.LauncherName = "before";
        vm.SaveLauncherConfig(flushSync: true);
        vm.LauncherName = "latest";
        // Keep the UI dispatcher occupied until the old writer has returned.
        var worker = new Thread(() => vm.FlushPendingConfigSave(syncToDisk: false));
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        vm.FlushPendingConfigSave();
        Assert.Equal("latest", JsonSerializer.Deserialize(File.ReadAllText(ZenithPaths.ConfigFilePath), LauncherJsonContext.Default.LauncherConfigData)!.LauncherName);
    }

    [AvaloniaFact]
    public void FailedConfigWriteRetainsSnapshotWithoutPublishingCache()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), service, new FakeAccountService(), initializeDiscordRpc: false);
        vm.LauncherName = "old";
        vm.SaveLauncherConfig(flushSync: true);
        using (File.OpenRead(ZenithPaths.ConfigFilePath))
        {
            vm.LauncherName = "new";
            vm.SaveLauncherConfig(flushSync: true);
            Assert.Equal("old", LauncherConfigData.Load().LauncherName);
            Assert.False(string.IsNullOrEmpty(vm.StatusText));
        }
        vm.FlushPendingConfigSave();
        LauncherConfigData.ResetCacheForTests();
        Assert.Equal("new", LauncherConfigData.Load().LauncherName);
    }
}
