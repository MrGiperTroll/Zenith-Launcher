using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using ZenithLauncher.ViewModels.Components;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class WaveSixTests
{
    private static Delegate[] Listeners(Type type, string name, object? source = null) =>
        (type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)!
            .GetValue(source) as Delegate)?.GetInvocationList() ?? [];

    [AvaloniaFact]
    public void CatalogRetainsLocalizationBetweenVisitsAndReleasesFiltersOnClose()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var launch = new FakeLaunchService();
        using var vm = new MainWindowViewModel(launch, service, new FakeAccountService(), initializeDiscordRpc: false);
        var browser = vm.ModpacksBrowser;
        vm.Navigation.AutoReloadCatalog = false;
        vm.NavigateToModpacks();
        vm.NavigateToProfiles();
        Dispatcher.UIThread.RunJobs();
        vm.NavigateToModpacks();
        int updates = 0;
        browser.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(browser.SearchPlaceholder)) updates++; };
        L10n.ApplyDisplay("English");
        Assert.Equal(1, updates);
        vm.Dispose();
        var listeners = Listeners(typeof(L10n), "LanguageChanged");
        foreach (var target in new object[] { vm, vm.LauncherSettingsVm, browser, browser.GameVersionFilter,
            browser.BrowserVersionFilter, browser.BrowserLoaderFilter, browser.BrowserSortFilter })
            Assert.DoesNotContain(listeners, d => ReferenceEquals(d.Target, target));
        Assert.DoesNotContain(Listeners(typeof(ModLoaderService), "Diagnostic"), d => ReferenceEquals(d.Target, vm));
        foreach (var name in new[] { "InstanceCreated", "InstanceDeleted", "InstancesChanged" })
            Assert.DoesNotContain(Listeners(typeof(InstanceService), name, service), d => ReferenceEquals(d.Target, vm));
        foreach (var name in new[] { "ProgressChanged", "CurrentFileChanged", "LogReceived" })
            Assert.Empty(Listeners(launch.GetType(), name, launch));
    }

    [AvaloniaFact]
    public void AvatarArrivingAfterCloseIsNotReattached()
    {
        using var profile = new ModrinthUserProfile();
        using var bitmap = new RenderTargetBitmap(new PixelSize(2, 2));
        profile.Dispose();
        profile.PublishAvatar(bitmap);
        Assert.Null(profile.AvatarBitmap);
    }

    [AvaloniaFact]
    public async Task RapidBackKeepsLogTimerAliveUntilShellCloses()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var instance = await service.CreateInstanceAsync("Timer", "1.20.1");
        Assert.NotNull(instance);
        using var vm = new MainWindowViewModel(new FakeLaunchService(), service, new FakeAccountService(), initializeDiscordRpc: false);
        vm.NavigateToEditInstance(instance, "Logs");
        var edit = vm.CurrentEditInstanceVm!;
        var timer = (DispatcherTimer)typeof(EditInstanceViewModel).GetField("_logTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(edit)!;
        vm.NavigateToProfiles();
        vm.GoBack();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(edit, vm.CurrentEditInstanceVm);
        Assert.True(timer.IsEnabled);
        vm.Dispose();
        Assert.False(timer.IsEnabled);
    }

    [AvaloniaFact]
    public void BrokenLanguageListenerDoesNotBlockLaterSubscribers()
    {
        using var scope = new TempAppDataScope();
        var called = false;
        void Fail() => throw new InvalidOperationException();
        void Refresh() => called = true;
        L10n.LanguageChanged += Fail;
        L10n.LanguageChanged += Refresh;
        try { L10n.ApplyDisplay("English"); }
        finally
        {
            L10n.LanguageChanged -= Fail;
            L10n.LanguageChanged -= Refresh;
        }
        Assert.True(called);
    }

    [AvaloniaFact]
    public async Task SharedProfileCopiesUseDedicatedDirectoriesAndKeepLoaderBuild()
    {
        using var scope = new TempAppDataScope();
        File.WriteAllText(ZenithPaths.ConfigFilePath, """{"SelectedDirectoryMode":"Shared"}""");
        using var service = new InstanceService();
        var source = await service.CreateInstanceAsync("Alpha", "1.20.1", "Fabric", "0.15.0");
        Assert.NotNull(source);
        Assert.EndsWith("shared_game", source.Path);
        File.WriteAllText(Path.Combine(source.Path, "options.txt"), "original");
        var launch = new LaunchViewModel(new FakeLaunchService(), new FakeAccountService(), service, new ConsoleViewModel());
        var manager = new InstancesViewModel(service, new ModLoaderService(), () => launch, () => null!, () => null!);
        await manager.OpenCopyDialog(source);
        var selective = new CloneProfileViewModel(source, service);
        await selective.CloneCommand.ExecuteAsync(null);
        var profiles = service.GetInstances();
        Assert.Equal(3, profiles.Count);
        foreach (var copy in profiles)
        {
            if (copy.Id == source.Id) continue;
            Assert.NotEqual(source.Path, copy.Path);
            Assert.Equal(source.LoaderVersion, copy.LoaderVersion);
            Assert.Equal("original", File.ReadAllText(Path.Combine(copy.Path, "options.txt")));
        }
    }

    [AvaloniaFact]
    public async Task ActiveSourcePreventsBothCloneCommandsFromPublishing()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var source = (await service.CreateInstanceAsync("Busy", "1.20.1"))!;
        using var live = ((IInstanceService)service).BeginProfileUse(source);
        var launch = new LaunchViewModel(new FakeLaunchService(), new FakeAccountService(), service, new ConsoleViewModel());
        var manager = new InstancesViewModel(service, new ModLoaderService(), () => launch, () => null!, () => null!);
        await manager.OpenCopyDialog(source);
        await new CloneProfileViewModel(source, service).CloneCommand.ExecuteAsync(null);
        Assert.Single(service.GetInstances());
        Assert.Empty(Directory.GetDirectories(scope.Dir, ".install-*"));
    }
    [AvaloniaFact]
    public async Task LockedFilePreventsPartialClonePublication()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var source = await service.CreateInstanceAsync("Alpha", "1.20.1");
        Assert.NotNull(source);
        using var locked = File.Open(Path.Combine(source.Path, "options.txt"), FileMode.Create, FileAccess.Write, FileShare.None);
        var launch = new LaunchViewModel(new FakeLaunchService(), new FakeAccountService(), service, new ConsoleViewModel());
        var manager = new InstancesViewModel(service, new ModLoaderService(), () => launch, () => null!, () => null!);
        await manager.OpenCopyDialog(source);
        var selective = new CloneProfileViewModel(source, service);
        await selective.CloneCommand.ExecuteAsync(null);
        Assert.Single(service.GetInstances());
        Assert.Empty(manager.Instances);
        Assert.Empty(Directory.GetDirectories(scope.Dir, ".install-*"));
    }

    [Fact]
    public void FailedServerReadCannotBecomeAnEmptyListAndOverwriteData()
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "servers.dat");
        byte[] corrupt = [10, 0, 0, 9];
        File.WriteAllBytes(path, corrupt);
        using var manager = new ServerManagerViewModel(path);
        manager.AddServerCommand.Execute(null);
        manager.EditorName = "Test";
        manager.EditorIp = "localhost";
        manager.SaveEditorCommand.Execute(null);
        Assert.Equal(corrupt, File.ReadAllBytes(path));
        Assert.Empty(manager.Servers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServerListReplacementBacksUpPreviousContents(bool gzip)
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "servers.dat");
        ServersDatService.Write(path, [new ServerEntry { Name = "First", Ip = "localhost" }]);
        if (gzip)
        {
            var raw = File.ReadAllBytes(path);
            using var output = File.Create(path);
            using var compressed = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Optimal);
            compressed.Write(raw);
        }
        ServersDatService.Write(path, [new ServerEntry { Name = "Next", Ip = "localhost" }]);
        Assert.Equal(gzip ? (byte)0x1F : (byte)10, File.ReadAllBytes(path)[0]);
        Assert.Equal("First", Assert.Single(ServersDatService.Read(path + ".bak")).Name);
        Assert.Equal("Next", Assert.Single(ServersDatService.Read(path)).Name);
    }

    [Fact]
    public void ConfigCacheSeparatesFilesWithIdenticalTimestamps()
    {
        using var scope = new TempAppDataScope();
        var active = ZenithPaths.ConfigFilePath;
        var old = Path.Combine(scope.Dir, "previous.json");
        File.WriteAllText(active, """{"LauncherName":"active"}""");
        File.WriteAllText(old, """{"LauncherName":"previous"}""");
        File.SetLastWriteTimeUtc(old, File.GetLastWriteTimeUtc(active));
        LauncherConfigData.UpdateCache(new LauncherConfigData { LauncherName = "previous" }, old);
        Assert.Equal("active", LauncherConfigData.Load().LauncherName);
    }
}
