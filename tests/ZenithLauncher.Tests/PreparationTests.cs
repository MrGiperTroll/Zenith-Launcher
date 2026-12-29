using System.IO.Compression;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CmlLib.Core;
using CmlLib.Core.Files;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Launch;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Components;

namespace ZenithLauncher.Tests;

public sealed class PreparationTests
{
    [Fact]
    public void DiscordDefaultsToPrivateAndPreservesSavedChoice()
    {
        Assert.False(new LauncherConfigData().DiscordRpcEnabled);
        foreach (var enabled in new[] { true, false })
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new LauncherConfigData { DiscordRpcEnabled = enabled });
            Assert.Equal(enabled, System.Text.Json.JsonSerializer.Deserialize<LauncherConfigData>(json)!.DiscordRpcEnabled);
        }
    }

    [Fact]
    public async Task OfflineUsesLocalMetadataAndRefusesMissingFilesWithoutHttp()
    {
        using var scope = new TempAppDataScope();
        using var job = new Preparation(true, _ => { }).Enter();
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateDirectory(Path.Combine(scope.Dir, "versions", "1.20.1"));
        File.WriteAllText(Path.Combine(dir.FullName, "1.20.1.json"),
            """{"id":"1.20.1","type":"release","mainClass":"example.Main","libraries":[],"minecraftArguments":"test"}""");
        var launcher = MinecraftGameInstaller.CreateLauncher(new MinecraftPath(scope.Dir));
        var version = await launcher.GetVersionAsync("1.20.1", ct);
        Assert.Equal("1.20.1", version.Id);
        var calls = 0;
        using var client = new HttpClient(new ContentIntegrityTests.Handler(_ => { calls++; throw new IOException(); }));
        var file = new GameFile("missing") { Path = Path.Combine(scope.Dir, "missing"), Url = "https://example.org/file" };
        var installer = new MinecraftGameInstaller(client);
        await Assert.ThrowsAsync<FileNotFoundException>(() => installer.Install([file], null, null, ct).AsTask());
        Assert.Equal(0, calls);
        File.WriteAllText(file.Path, "cached");
        await installer.Install([file], null, null, ct);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task LocalInstallChecksClientAndAssetsWithoutContactingMojang()
    {
        using var scope = new TempAppDataScope();
        using var job = new Preparation(true, _ => { }).Enter();
        var ct = TestContext.Current.CancellationToken;
        var root = scope.Dir;
        var dir = Directory.CreateDirectory(Path.Combine(root, "versions", "1.20.1")).FullName;
        var asset = Convert.ToHexStringLower(SHA1.HashData("stone"u8));
        var index = System.Text.Json.JsonSerializer.Serialize(new { objects = new { stone = new { hash = asset, size = 5 } } });
        var indexDir = Directory.CreateDirectory(Path.Combine(root, "assets", "indexes")).FullName;
        File.WriteAllText(Path.Combine(indexDir, "test.json"), index);
        var version = new
        {
            id = "1.20.1", type = "release", mainClass = "example.Main", libraries = Array.Empty<string>(),
            assets = "test", minecraftArguments = "test",
            assetIndex = new { id = "test", size = index.Length, url = "https://example.org/test.json",
                sha1 = Convert.ToHexStringLower(SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(index))) },
            downloads = new { client = new { size = 6, url = "https://example.org/client.jar",
                sha1 = Convert.ToHexStringLower(SHA1.HashData("client"u8)) } }
        };
        File.WriteAllText(Path.Combine(dir, "1.20.1.json"), System.Text.Json.JsonSerializer.Serialize(version));
        File.WriteAllText(Path.Combine(dir, "1.20.1.jar"), "client");
        var objects = Directory.CreateDirectory(Path.Combine(root, "assets", "objects", asset[..2])).FullName;
        File.WriteAllText(Path.Combine(objects, asset), "stone");
        var launcher = MinecraftGameInstaller.CreateLauncher(new MinecraftPath(root));
        await launcher.InstallAsync("1.20.1", ct);
        File.WriteAllText(Path.Combine(objects, asset), "wrong");
        await Assert.ThrowsAsync<FileNotFoundException>(() => launcher.InstallAsync("1.20.1", ct).AsTask());
    }

    [Fact]
    public async Task PreparedProfileFallsBackWhenRouterHasNoUplink()
    {
        using var scope = new TempAppDataScope();
        using var job = new Preparation(false, _ => { }).Enter();
        var profile = new InstanceModel();
        Preparation.Remember(profile, profile.Version);
        using var client = new HttpClient(new ContentIntegrityTests.Handler(_ => throw new HttpRequestException()));
        await job.DetectOfflineAsync(profile, TestContext.Current.CancellationToken, client);
        Assert.True(job.Offline);
    }

    [Fact]
    public void AutoLoaderIsRememberedOnlyForMatchingProfile()
    {
        using var scope = new TempAppDataScope();
        var instance = new InstanceModel { Id = "test", Version = "1.20.1", LoaderType = "Fabric", LoaderVersion = "Latest (Auto)" };
        Preparation.Remember(instance, "fabric-loader-0.16.1-1.20.1");
        Assert.Equal("fabric-loader-0.16.1-1.20.1", Preparation.LocalTarget(instance));
        instance.Version = "1.21";
        Assert.Throws<FileNotFoundException>(() => Preparation.LocalTarget(instance));
    }

    [Fact]
    public async Task OnlyDamagedModIsReplacedAndOriginalIsBackedUp()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var original = Path.Combine(scope.Dir, "test.jar");
        var good = Path.Combine(scope.Dir, "good.jar");
        using (var jar = ZipFile.Open(good, ZipArchiveMode.Create)) jar.CreateEntry("fabric.mod.json");
        var file = new ModrinthVersionFile { Filename = "test.jar", Sha512 = Convert.ToHexString(SHA512.HashData(File.ReadAllBytes(good))) };
        int calls = 0;
        Task Download(ModrinthVersionFile _, string stage, CancellationToken token)
        {
            calls++;
            File.Copy(good, stage);
            return Task.CompletedTask;
        }
        File.WriteAllText(original, "broken");
        await Assert.ThrowsAsync<InvalidDataException>(() => ModRepair.RepairAsync(original, file,
            (_, stage, token) => File.WriteAllTextAsync(stage, "bad response", token), ct));
        Assert.Equal("broken", File.ReadAllText(original));
        Assert.True(await ModRepair.RepairAsync(original, file, Download, ct));
        Assert.Equal("broken", File.ReadAllText(Directory.GetFiles(scope.Dir, "*.bak").Single()));
        Assert.False(await ModRepair.RepairAsync(original, file, Download, ct));
        using (var jar = ZipFile.Open(original, ZipArchiveMode.Update)) jar.CreateEntry("local-edit");
        Assert.Null(await ModRepair.RepairAsync(original, file, Download, ct));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task LocalModCheckPreservesWorldsSettingsAndUnmanagedFiles()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var mods = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        var world = Directory.CreateDirectory(Path.Combine(scope.Dir, "saves", "test")).FullName;
        var files = new[] { Path.Combine(world, "level.dat"), Path.Combine(scope.Dir, "options.txt"),
            Path.Combine(mods, "custom.jar"), Path.Combine(mods, "old.jar.disabled") };
        foreach (var path in files) File.WriteAllText(path, "unchanged");
        var result = await ModRepair.CheckAsync(scope.Dir, null, ct);
        Assert.Equal((0, 1), result);
        Assert.Throws<InvalidDataException>(() => ModRepair.CheckLocal(scope.Dir, ct));
        Assert.All(files, path => Assert.Equal("unchanged", File.ReadAllText(path)));
    }

    [AvaloniaFact]
    public async Task LaunchBarAndPauseResumeUseSelectedProfile()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("Test", "1.20.1", "Vanilla");
        var fake = new FakeLaunchService();
        var vm = new MainWindowViewModel(fake, instances, new FakeAccountService(), initializeDiscordRpc: false);
        vm.SelectedInstance = profile;
        var bar = new BottomLaunchBarControl { DataContext = vm };
        var window = new Window { Width = 800, Height = 480, Content = bar };
        window.Show();
        try
        {
            var button = Assert.Single(bar.GetVisualDescendants().OfType<Button>());
            Assert.Same(vm.LaunchOrCancelCommand, button.Command);
            var launch = vm.Launch.LaunchOrCancelAsync();
            await fake.LaunchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            vm.Launch.PausePreparationCommand.Execute(null);
            await launch;
            Assert.Equal(L10n.T("pack_manual_continue"), vm.LaunchButtonText);
            Assert.Equal(0, fake.KillCalls);
            fake.CompleteImmediately = true;
            await vm.Launch.LaunchOrCancelAsync();
            Assert.Equal(2, fake.LaunchCalls);
            Assert.Equal(L10n.T("btn_launch_game"), vm.LaunchButtonText);
        }
        finally { window.Close(); }
    }
}
