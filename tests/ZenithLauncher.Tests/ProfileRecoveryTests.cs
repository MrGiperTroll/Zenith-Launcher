using System.Text.Json;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public class ProfileRecoveryTests
{
    [Fact]
    public async Task UnreadableIndexCannotBeReplacedByEmptySession()
    {
        using var scope = new TempAppDataScope();
        File.WriteAllText(ZenithPaths.ConfigFilePath, """{"SelectedDirectoryMode":"Shared"}""");
        using (var original = new InstanceService())
            await original.CreateInstanceAsync("Общий профиль", "1.21.4");
        var path = Path.Combine(scope.Dir, "instances.json");
        var before = File.ReadAllBytes(path);
        using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        using var service = new InstanceService();
        held.Dispose();
        service.SetSelectedInstance("stale");
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.True(service.SyncFromDiskIfChanged());
        Assert.NotNull(await service.CreateInstanceAsync("Новый профиль", "1.20.4"));
        using var reopened = new InstanceService();
        Assert.Equal(2, reopened.GetInstances().Count);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task InvalidIndexBlocksCreationUntilRepaired(string json)
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "instances.json");
        File.WriteAllText(path, json);
        using var service = new InstanceService();
        Assert.Null(await service.CreateInstanceAsync("New", "1.21.4"));
        Assert.Equal(json, File.ReadAllText(path));
        Assert.Empty(Directory.GetDirectories(Path.Combine(scope.Dir, "instances")));
    }

    [Fact]
    public async Task FailedCreationDoesNotPublishOrLeaveDiscoverableFolder()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var first = (await service.CreateInstanceAsync("Первая сборка", "1.21.4"))!;
        var notified = false;
        service.InstanceCreated += _ => notified = true;
        using (File.OpenRead(Path.Combine(scope.Dir, "instances.json")))
            Assert.Null(await service.CreateInstanceAsync("Вторая сборка", "1.20.4", "Fabric"));
        Assert.False(notified);
        Assert.Equal(first.Id, service.SelectedInstanceId);
        using var reopened = new InstanceService();
        Assert.Equal(first.Id, Assert.Single(reopened.GetInstances()).Id);
    }

    [Fact]
    public async Task FailedRenameRestoresDirectoryAndIndex()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var profile = (await service.CreateInstanceAsync("Мой профиль", "1.21.4"))!;
        var path = profile.Path;
        File.WriteAllText(Path.Combine(path, "level.dat"), "world");
        using (File.OpenRead(Path.Combine(scope.Dir, "instances.json")))
            Assert.False((await service.RenameInstanceAsync(profile, "Новый профиль")).ok);
        Assert.Equal(path, profile.Path);
        Assert.Equal("Мой профиль", profile.Name);
        Assert.Equal("world", File.ReadAllText(Path.Combine(path, "level.dat")));
        using var reopened = new InstanceService();
        Assert.Equal(path, Assert.Single(reopened.GetInstances()).Path);
        Assert.True((await service.RenameInstanceAsync(profile, "Новый профиль")).ok);
        Assert.Equal("world", File.ReadAllText(Path.Combine(profile.Path, "level.dat")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("{}")]
    public void UnreadableMirrorNeverRegistersFallbackVersion(string? corrupt)
    {
        using var scope = new TempAppDataScope();
        var dir = Directory.CreateDirectory(Path.Combine(scope.Dir, "instances", "Моя сборка")).FullName;
        var file = Path.Combine(dir, "instance.json");
        var valid = JsonSerializer.Serialize(new InstanceModel { Name = "Моя сборка", Version = "1.21.4", LoaderType = "Fabric", Path = dir });
        File.WriteAllText(file, corrupt ?? valid);
        using (corrupt == null ? File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        using (var service = new InstanceService())
            Assert.Empty(service.GetInstances());
        if (corrupt != null) File.WriteAllText(file, valid);
        using var reopened = new InstanceService();
        var recovered = Assert.Single(reopened.GetInstances());
        Assert.Equal("1.21.4", recovered.Version);
        Assert.Equal("Fabric", recovered.LoaderType);
    }

    [AvaloniaFact]
    public async Task RunningProcessBlocksDeletionEvenBeforeDispatcherUpdatesModel()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("Сборка", "1.21.4"))!;
        var service = new LaunchService(instances);
        var process = new System.Diagnostics.Process
        {
            StartInfo = new(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c set /p input=")
            {
                RedirectStandardInput = true, CreateNoWindow = true
            }
        };
        service.StartMonitoredGameProcess(profile, new AccountModel(), process, Path.Combine(scope.Dir, "game.log"),
            TestContext.Current.CancellationToken);
        var exit = service.GetExitTask(process);
        try
        {
            Assert.NotNull(exit);
            Assert.Throws<InvalidOperationException>(() => instances.DeleteInstance(profile.Id));
        }
        finally
        {
            process.StandardInput.Close();
        }
        await exit.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        instances.DeleteInstance(profile.Id);
        Assert.Empty(instances.GetInstances());
    }

    [AvaloniaFact]
    public async Task LaunchBlocksDestructiveChangesAcrossReloadUntilCancelled()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var profile = (await service.CreateInstanceAsync("Мой профиль", "1.21.4"))!;
        var launch = new FakeLaunchService();
        var vm = new LaunchViewModel(launch, new FakeAccountService(), service, new ConsoleViewModel())
        {
            GetSelectedInstance = () => profile
        };
        var pending = vm.LaunchGameAsync();
        try
        {
            await launch.LaunchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Directory.CreateDirectory(Path.Combine(scope.Dir, "instances", "Другой"));
            Assert.True(service.SyncFromDiskIfChanged());
            var current = service.GetInstances().Single(i => i.Id == profile.Id);
            Assert.False((await service.RenameInstanceAsync(current, "Renamed")).ok);
            var migration = new InstanceVersionMigrationService(service, new ContentUpdateService());
            await Assert.ThrowsAsync<InvalidOperationException>(() => migration.ApplyAsync(
                new(current, "1.20.1", "Vanilla", "", false, false, false), cancellationToken: TestContext.Current.CancellationToken));
            Assert.Throws<InvalidOperationException>(() => service.DeleteInstance(profile.Id));
            Assert.True(Directory.Exists(profile.Path));
        }
        finally
        {
            vm.StopInstance(profile);
            await pending;
        }
        service.DeleteInstance(profile.Id);
        launch.CompleteImmediately = true;
        await vm.LaunchGameAsync();
        Assert.Equal(1, launch.LaunchCalls);
    }

    [Fact]
    public async Task SeparateProfileCannotReuseAnotherProfilesSanitizedPath()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var first = (await service.CreateInstanceAsync("Сборка: 1", "1.21.4"))!;
        var second = (await service.CreateInstanceAsync("Сборка_ 1", "1.20.1"))!;
        Assert.NotEqual(first.Path, second.Path);
        File.WriteAllText(Path.Combine(first.Path, "level.dat"), "keep");
        service.DeleteInstance(second.Id);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(first.Path, "level.dat")));
    }
}
