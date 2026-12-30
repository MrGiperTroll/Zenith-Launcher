using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public class ProfileUiContractTests
{
    [AvaloniaFact]
    public async Task LatestLoaderRequestOwnsBuildAndCreateCommand()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var vm = new CreateProfileViewModel(service, new ModLoaderService(), false, true, false, false, false, () => 3072, false);
        var pending = new Dictionary<string, TaskCompletionSource<List<string>>>();
        vm.LoaderBuildsProviderOverride = (game, loader) => (pending[game] = new()).Task;
        vm.SupportedGamesProviderOverride = _ => Task.FromResult<HashSet<string>?>(null);
        vm.SelectedVersion = "1.20.1";
        vm.SelectedLoader = "Fabric";
        pending["1.20.1"].SetResult(new() { "0.15.0" });
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.CanCreate);
        vm.SelectedVersion = "1.21.4";
        Assert.False(vm.CanCreate);
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Empty(service.GetInstances());
        vm.SelectedVersion = "1.21.5";
        pending["1.21.5"].SetResult(new() { "0.16.2" });
        Dispatcher.UIThread.RunJobs();
        pending["1.21.4"].SetResult(new() { "0.16.1" });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("0.16.2", vm.SelectedLoaderBuild);
        Assert.True(vm.CanCreate);
        await vm.CreateCommand.ExecuteAsync(null);
        var profile = Assert.Single(service.GetInstances());
        Assert.Equal("1.21.5", profile.Version);
        Assert.Equal("0.16.2", profile.LoaderVersion);
    }

    [AvaloniaFact]
    public void LateLoaderSupportCannotFilterVanillaSelection()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var vm = new CreateProfileViewModel(service, new ModLoaderService(), false, true, false, false, false, null, false);
        var pending = new TaskCompletionSource<HashSet<string>?>();
        vm.SupportedGamesProviderOverride = _ => pending.Task;
        vm.LoaderBuildsProviderOverride = (_, _) => Task.FromResult(new List<string> { "0.15.0" });
        vm.SelectedVersion = "1.20.1";
        vm.SelectedLoader = "Fabric";
        vm.SelectedLoader = "Vanilla";
        Dispatcher.UIThread.RunJobs();
        pending.SetResult(new HashSet<string>());
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Vanilla", vm.SelectedLoader);
        Assert.Equal("1.20.1", vm.SelectedVersion);
        Assert.True(vm.CanCreate);
    }

    [AvaloniaFact]
    public void WizardResetAndValidationReflectActualState()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var vm = new CreateProfileViewModel(service, new ModLoaderService(), false, true, false, false, false, () => 3072, false);
        var invalidNotified = false;
        vm.PropertyChanged += (_, e) => invalidNotified |= e.PropertyName == nameof(vm.IsNameInvalid);
        vm.ProfileName = "";
        Assert.True(invalidNotified);
        Assert.True(vm.IsNameInvalid);
        vm.IsFullscreen = true;
        vm.SelectedRamMb = 1024;
        vm.ShowSnapshots = true;
        vm.ShowReleases = false;
        vm.SelectedResolution = "1024x768";
        vm.SelectedJavaMode = "Custom";
        vm.CustomJavaPath = "test-java";
        vm.ResetWizardCommand.Execute(null);
        Assert.False(vm.IsNameInvalid);
        Assert.False(vm.IsFullscreen);
        Assert.True(vm.ShowReleases);
        Assert.False(vm.ShowSnapshots);
        Assert.Equal(3072, vm.SelectedRamMb);
        Assert.Equal("Recommended", vm.SelectedJavaMode);
        Assert.Empty(vm.CustomJavaPath);
    }

    [AvaloniaFact]
    public async Task BothCloneCommandsPreserveProfileOverridesWithoutPlayHistory()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var source = (await service.CreateInstanceAsync("Source", "1.20.1", "Fabric", "0.15.0"))!;
        source.RamMb = 2048;
        source.GameWidth = 1111;
        source.GameHeight = 777;
        source.JavaMode = "Custom";
        source.CustomJavaPath = "test-java";
        source.JvmArgs = "-Dtest=true";
        source.PlaytimeSeconds = 120;
        source.ModpackSource = ContentSource.Modrinth;
        source.ModpackId = "pack-id";
        source.ModpackVersion = "pack-version";
        await service.SaveInstanceAsync(source);
        var launch = new LaunchViewModel(new FakeLaunchService(), new FakeAccountService(), service, new ConsoleViewModel());
        var manager = new InstancesViewModel(service, new ModLoaderService(), () => launch, () => null!, () => null!);
        await manager.OpenCopyDialog(source);
        var full = Assert.Single(service.GetInstances(), x => x.Id != source.Id);
        Assert.Equal(source.ModpackId, full.ModpackId);
        Assert.Equal(source.ModpackVersion, full.ModpackVersion);
        await new CloneProfileViewModel(source, service).CloneCommand.ExecuteAsync(null);
        Assert.Equal(3, service.GetInstances().Count);
        foreach (var copy in service.GetInstances().Where(x => x.Id != source.Id))
        {
            Assert.NotEqual(source.Path, copy.Path);
            Assert.Equal(source.RamMb, copy.RamMb);
            Assert.Equal(source.GameWidth, copy.GameWidth);
            Assert.Equal(source.GameHeight, copy.GameHeight);
            Assert.Equal(source.JavaMode, copy.JavaMode);
            Assert.Equal(source.CustomJavaPath, copy.CustomJavaPath);
            Assert.Equal(source.JvmArgs, copy.JvmArgs);
            Assert.Equal(0, copy.PlaytimeSeconds);
        }
    }

    [AvaloniaFact]
    public async Task LaunchDisabledUntilProfileExists()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var launch = new LaunchViewModel(new FakeLaunchService(), new FakeAccountService(), service, new ConsoleViewModel());
        Assert.False(launch.CanLaunchOrCancel);
        var profile = (await service.CreateInstanceAsync("Launch", "1.20.1"))!;
        service.SetSelectedInstance(profile.Id);
        launch.NotifyInstanceChanged();
        Assert.True(launch.CanLaunchOrCancel);
    }
}
