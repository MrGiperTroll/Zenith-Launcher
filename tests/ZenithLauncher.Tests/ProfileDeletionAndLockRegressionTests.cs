using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class ProfileDeletionAndLockRegressionTests
{
    private static void CreateFabricModJar(string jarPath, string modId, string mcRange)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(jarPath)!);
        using var zip = ZipFile.Open(jarPath, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("fabric.mod.json");
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write($$"""
        {
          "schemaVersion": 1,
          "id": "{{modId}}",
          "version": "1.0.0",
          "name": "Test Fabric Mod",
          "depends": {
            "fabricloader": ">=0.15.0",
            "minecraft": "{{mcRange}}"
          }
        }
        """);
    }

    [AvaloniaFact]
    public async Task DeleteProfile_WithReadOnlyFiles_NavHistoryEditVm_AndActiveInstanceWatcher_Succeeds()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("LockedProfile", "1.20.1", "Fabric", "0.15.11");
        Assert.NotNull(profile);

        var modsDir = Directory.CreateDirectory(Path.Combine(profile!.Path, "mods")).FullName;
        var roSubDir = Directory.CreateDirectory(Path.Combine(modsDir, "nested_ro")).FullName;
        var roFile = Path.Combine(roSubDir, "readonly-mod.jar");
        CreateFabricModJar(roFile, "ro_mod", "1.20.1");
        File.SetAttributes(roFile, FileAttributes.ReadOnly);
        File.SetAttributes(roSubDir, FileAttributes.ReadOnly);

        using var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);

        // Open EditInstance on Mods tab (starts FileSystemWatcher on mods/), then navigate back to Profiles
        // so EditInstanceViewModel remains in _navHistory.
        mainVm.NavigateToProfiles();
        mainVm.NavigateToEditInstance(profile, "Mods");
        Assert.NotNull(mainVm.CurrentEditInstanceVm);
        mainVm.Navigation.GoBack();
        Assert.True(mainVm.Navigation.CanGoForward);

        mainVm.InstancesManager.RequestDeleteProfile(profile);
        await mainVm.InstancesManager.ConfirmDeleteProfileAsync();

        Assert.False(Directory.Exists(profile.Path));
        Assert.DoesNotContain(instances.GetInstances(), i => i.Id == profile.Id);
        Assert.False(mainVm.Navigation.CanGoForward);
    }

    [AvaloniaFact]
    public async Task RenameProfile_WithNavHistoryEditVm_AndActiveInstanceWatcher_Succeeds()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("OldPackName", "1.20.1", "Fabric", "0.15.11");
        Assert.NotNull(profile);

        var modsDir = Directory.CreateDirectory(Path.Combine(profile!.Path, "mods")).FullName;
        CreateFabricModJar(Path.Combine(modsDir, "sample.jar"), "sample", "1.20.1");

        using var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);
        mainVm.NavigateToEditInstance(profile, "Mods");
        mainVm.NavigateToProfiles();

        var oldPath = profile.Path;
        var (ok, error) = await instances.RenameInstanceAsync(profile, "NewPackName");

        Assert.True(ok, error);
        Assert.False(Directory.Exists(oldPath));
        Assert.True(Directory.Exists(profile.Path));
        Assert.Equal("NewPackName", profile.Name);
    }

    [AvaloniaFact]
    public async Task ApplyVersionChangeAsync_WithActiveModsTabWatcher_MovesModsWithoutAccessDenied()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        using var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("ActiveModsWatcher", "1.20.1", "Fabric", "0.15.11");
        Assert.NotNull(profile);

        var modsDir = Path.Combine(profile!.Path, "mods");
        var modPath = Path.Combine(modsDir, "old_mod-1.0.0.jar");
        CreateFabricModJar(modPath, "old_mod", "1.20.1");

        using var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);
        using var editVm = new EditInstanceViewModel(profile, mainVm, instances)
        {
            VersionCatalogLoaderOverride = _ => Task.FromResult(new List<CachedVersionEntry>
            {
                new() { Name = "1.21.1", Type = "release" },
                new() { Name = "1.20.1", Type = "release" }
            }),
            LoaderBuildsProviderOverride = (_, _) => Task.FromResult(new List<string> { "0.16.5", "0.15.11" })
        };

        // Activate the Mods tab so ModList starts its FileSystemWatcher on mods/.
        editVm.SelectTab("Mods");
        Assert.True(editVm.IsModsTab);

        await editVm.OpenChangeVersionDialogAsync(ct);
        editVm.SelectedChangeMcVersion = "1.21.1";
        await editVm.RefreshChangeLoaderVersionsAsync(ct);
        await editVm.RefreshVersionChangeModAuditAsync(ct);
        editVm.MigrateModsOnVersionChange = false;
        editVm.DisableIncompatibleModsOnVersionChange = true;

        await editVm.ApplyVersionChangeAsync(ct);

        Assert.Equal("1.21.1", profile.Version);
        Assert.False(File.Exists(modPath));
        Assert.True(File.Exists(modPath + ".disabled"));
    }
}
