using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Tests;

public class CatalogTargetInstanceTests
{
    private static ModpacksBrowserViewModel CreateBrowser()
    {
        var instances = new InstanceService();
        var loaders = new ModLoaderService();
        return new ModpacksBrowserViewModel(instances, loaders);
    }

    private static InstanceModel CreateTestInstance(string rootDir, string name, string version, string loaderType)
    {
        var path = Path.Combine(rootDir, "instances", name);
        Directory.CreateDirectory(path);
        return new InstanceModel
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Version = version,
            LoaderType = loaderType,
            Path = path
        };
    }

    [Fact]
    public void EnterInstanceContext_SetsTargetStateFiltersAndWorlds()
    {
        using var scope = new TempAppDataScope();
        var inst = CreateTestInstance(scope.Dir, "ForgeProfile", "1.20.1", "Forge");
        var worldDir = Path.Combine(inst.Path, "saves", "SurvivalWorld");
        Directory.CreateDirectory(worldDir);
        File.WriteAllText(Path.Combine(worldDir, "level.dat"), "stub");

        using var vm = CreateBrowser();
        vm.EnterInstanceContext(inst, contentType: "Mods", selectedWorld: "SurvivalWorld", reload: false);

        Assert.True(vm.HasTargetInstance);
        Assert.Same(inst, vm.TargetInstance);
        Assert.True(vm.TargetHasModsSupport);
        Assert.True(vm.TargetHasShaderSupport);
        Assert.Equal("mod", vm.SelectedProjectType);
        Assert.Equal("1.20.1", vm.SelectedVersion);
        Assert.Equal(new[] { "1.20.1" }, vm.BrowserVersionFilter.SelectedVersions);
        Assert.Equal("forge", vm.SelectedLoader);
        Assert.Equal(new[] { "forge" }, vm.BrowserLoaderFilter.SelectedLoaders);
        Assert.Equal(new[] { "forge" }, vm.EffectiveLoaderFacets);
        Assert.Equal("SurvivalWorld", vm.SelectedTargetWorld);
        Assert.Contains("SurvivalWorld", vm.AvailableTargetWorlds);

        // Cache key must not include the instance filesystem path
        var cacheKey = vm.BuildFirstPageCacheKey();
        Assert.DoesNotContain(inst.Path, cacheKey, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(inst.Id, cacheKey, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnterInstanceContext_VanillaFallsBackToResourcePacksAndOmitsLoaderFacets()
    {
        using var scope = new TempAppDataScope();
        var vanilla = CreateTestInstance(scope.Dir, "VanillaProfile", "1.21.1", "Vanilla");

        using var vm = CreateBrowser();
        vm.EnterInstanceContext(vanilla, contentType: "mod", reload: false);

        Assert.True(vm.HasTargetInstance);
        Assert.False(vm.TargetHasModsSupport);
        Assert.False(vm.TargetHasShaderSupport);
        Assert.Equal("resourcepack", vm.SelectedProjectType);
        Assert.Equal("1.21.1", vm.EffectiveVersion);
        Assert.Empty(vm.EffectiveLoaderFacets);
        Assert.Equal("", vm.EffectiveCurseForgeLoader);

        // Requesting modpack or shader on Vanilla also falls back to resourcepack
        vm.EnterInstanceContext(vanilla, contentType: "modpack", reload: false);
        Assert.Equal("resourcepack", vm.SelectedProjectType);

        vm.EnterInstanceContext(vanilla, contentType: "shader", reload: false);
        Assert.Equal("resourcepack", vm.SelectedProjectType);

        // OptiFine supports shaders but not mods
        var optifine = CreateTestInstance(scope.Dir, "OptiFineProfile", "1.20.1", "OptiFine");
        vm.EnterInstanceContext(optifine, contentType: "shader", reload: false);
        Assert.False(vm.TargetHasModsSupport);
        Assert.True(vm.TargetHasShaderSupport);
        Assert.Equal("shader", vm.SelectedProjectType);
        Assert.Empty(vm.EffectiveLoaderFacets);
    }

    [Fact]
    public void TargetInstanceMode_FiltersAreEditableAndResetRestoresTargetDefaults()
    {
        using var scope = new TempAppDataScope();
        var inst = CreateTestInstance(scope.Dir, "FabricProfile", "1.20.4", "Fabric");

        using var vm = CreateBrowser();
        vm.EnterInstanceContext(inst, contentType: "mod", reload: false);

        // User can manually edit version and loader filters in profile mode
        vm.BrowserVersionFilter.SelectVersions(new[] { "1.21.1" }, notifyEvent: false);
        vm.BrowserLoaderFilter.SelectLoaders(new[] { "neoforge" }, notifyEvent: false);
        vm.SelectedCategory = "optimization";
        vm.SelectedSort = "Downloads";

        Assert.Equal("1.21.1", vm.EffectiveVersion);
        Assert.Equal(new[] { "neoforge" }, vm.EffectiveLoaderFacets);
        Assert.Equal("Downloads", vm.SelectedSort);

        // Resetting filters clears search/category/sort and restores TargetInstance version & loader
        vm.ResetFiltersCore(reload: false);

        Assert.Equal("", vm.SearchQuery);
        Assert.Equal("", vm.SelectedCategory);
        Assert.Equal("Relevance", vm.SelectedSort);
        Assert.Equal("1.20.4", vm.EffectiveVersion);
        Assert.Equal(new[] { "1.20.4" }, vm.BrowserVersionFilter.SelectedVersions);
        Assert.Equal(new[] { "fabric" }, vm.BrowserLoaderFilter.SelectedLoaders);
        Assert.Equal(new[] { "fabric" }, vm.EffectiveLoaderFacets);
    }

    [Fact]
    public void ClearInstanceContext_ReturnsToGlobalMode()
    {
        using var scope = new TempAppDataScope();
        var inst = CreateTestInstance(scope.Dir, "QuiltProfile", "1.20.1", "Quilt");

        using var vm = CreateBrowser();
        vm.EnterInstanceContext(inst, contentType: "mod", reload: false);
        Assert.True(vm.HasTargetInstance);

        vm.ClearInstanceContext(reload: false);

        Assert.False(vm.HasTargetInstance);
        Assert.Null(vm.TargetInstance);
        Assert.True(vm.TargetHasModsSupport);
        Assert.True(vm.TargetHasShaderSupport);
        Assert.Equal("", vm.SelectedVersion);
        Assert.Empty(vm.BrowserVersionFilter.SelectedVersions);
        Assert.Equal("", vm.SelectedLoader);
        Assert.Empty(vm.BrowserLoaderFilter.SelectedLoaders);
        Assert.Empty(vm.AvailableTargetWorlds);
        Assert.Equal("", vm.SelectedTargetWorld);
    }

    [Fact]
    public async Task UpdateInstalledFlagsAsync_InTargetInstanceMode_DetectsModsAndResourcePacks()
    {
        using var scope = new TempAppDataScope();
        var inst = CreateTestInstance(scope.Dir, "InstalledCheckProfile", "1.20.1", "Fabric");

        var modsDir = Path.Combine(inst.Path, "mods");
        var rpDir = Path.Combine(inst.Path, "resourcepacks");
        Directory.CreateDirectory(modsDir);
        Directory.CreateDirectory(rpDir);

        File.WriteAllText(Path.Combine(modsDir, "sodium-fabric-0.5.8.jar"), "jar");
        ContentInstalledRegistry.MarkInstalled(inst.Path, "AANobbMI", "sodium-fabric-0.5.8.jar");

        File.WriteAllText(Path.Combine(rpDir, "faithful-32x.zip"), "zip");
        ContentInstalledRegistry.MarkInstalled(inst.Path, "rp-faithful", "faithful-32x.zip");

        using var vm = CreateBrowser();
        vm.EnterInstanceContext(inst, contentType: "mod", reload: false);

        var installedMod = new ModrinthProjectItemViewModel { ProjectId = "AANobbMI", Slug = "sodium", Title = "Sodium", ProjectType = "mod" };
        var missingMod = new ModrinthProjectItemViewModel { ProjectId = "missing-id", Slug = "lithium", Title = "Lithium", ProjectType = "mod" };
        vm.Results.Add(installedMod);
        vm.Results.Add(missingMod);

        await vm.UpdateInstalledFlagsAsync();

        Assert.True(installedMod.IsInstalled);
        Assert.False(missingMod.IsInstalled);

        // Switch to resource packs and verify detection against resourcepacks/
        vm.EnterInstanceContext(inst, contentType: "resourcepack", reload: false);
        vm.Results.Clear();
        var installedRp = new ModrinthProjectItemViewModel { ProjectId = "rp-faithful", Slug = "faithful", Title = "Faithful", ProjectType = "resourcepack" };
        var missingRp = new ModrinthProjectItemViewModel { ProjectId = "rp-other", Slug = "otherpack", Title = "Other", ProjectType = "resourcepack" };
        vm.Results.Add(installedRp);
        vm.Results.Add(missingRp);

        await vm.UpdateInstalledFlagsAsync();

        Assert.True(installedRp.IsInstalled);
        Assert.False(missingRp.IsInstalled);
    }

    [Fact]
    public void CatalogMergeHelper_SortGameVersionsDesc_SortsCorrectly()
    {
        var input = new[] { "1.12.2", "1.20.1", "1.21.4", "1.20.1", "b1.7.3", "a1.2.6", "1.21", "All versions", "", "1.16.5" };
        var sorted = CatalogMergeHelper.SortGameVersionsDesc(input);

        Assert.Equal(
            new[] { "All versions", "1.21.4", "1.21", "1.20.1", "1.16.5", "1.12.2", "b1.7.3", "a1.2.6" },
            sorted);
    }

    [Fact]
    public async Task ModpackInstalledState_RespectsSelectedGameVersionFilter()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var p1 = await instances.CreateInstanceAsync("FO_26_4_1", "26.4.1", "Fabric");
        var p2 = await instances.CreateInstanceAsync("FO_26_3", "26.3", "Fabric");
        Assert.NotNull(p1);
        Assert.NotNull(p2);
        p1!.ModpackId = "1KVo5zza";
        p1.ModpackSource = ContentSource.Modrinth;
        p1.ModpackVersion = "16.1.0";
        p2!.ModpackId = "1KVo5zza";
        p2.ModpackSource = ContentSource.Modrinth;
        p2.ModpackVersion = "15.0.0";

        var session = new CatalogProfileSession(instances);
        var pack = new CatalogHit { ProjectId = "1KVo5zza", ProjectType = "modpack", Source = ContentSource.Modrinth };

        // 0 selected versions -> installed if any profile matches
        var noneSelected = await session.StatesAsync([pack], null, "modpack", "", () => false, []);
        Assert.True(noneSelected[0].Installed);

        // 1 unmatched version -> NOT installed
        var unmatchedSingle = await session.StatesAsync([pack], null, "modpack", "", () => false, ["1.21.3"]);
        Assert.False(unmatchedSingle[0].Installed);

        // 1 matched version -> installed with that exact version metadata
        var matchedSingle = await session.StatesAsync([pack], null, "modpack", "", () => false, ["26.3"]);
        Assert.True(matchedSingle[0].Installed);
        Assert.Equal("26.3", matchedSingle[0].Game);
        Assert.Equal("15.0.0", matchedSingle[0].Pack);

        // 2 selected versions where only 1 is installed -> NOT installed
        var partialMulti = await session.StatesAsync([pack], null, "modpack", "", () => false, ["1.21.3", "26.4.1"]);
        Assert.False(partialMulti[0].Installed);

        // 2 selected versions where ALL are installed -> installed
        var fullMulti = await session.StatesAsync([pack], null, "modpack", "", () => false, ["26.3", "26.4.1"]);
        Assert.True(fullMulti[0].Installed);

        // ResolveSinglePack narrows deletion target to the selected game version
        Assert.Null(session.ResolveSinglePack(pack));
        Assert.Null(session.ResolveSinglePack(pack, ["1.21.3"]));
        Assert.Equal(p2.Id, session.ResolveSinglePack(pack, ["26.3"])?.Id);
        Assert.Equal(p1.Id, session.ResolveSinglePack(pack, ["26.4.1"])?.Id);
    }

    [Fact]
    public void SelectMatchingGameVersions_SelectsAllAvailableMatchesWithoutAddingMissing()
    {
        var filter = new GameVersionFilterViewModel();
        filter.SetVersions(["1.21.3", "1.20.1", "1.8.9"]);

        CatalogProjectDetailsHelper.SelectMatchingGameVersions(filter, ["1.21.3", "1.8.9", "1.7.10"]);

        Assert.Equal(new[] { "1.21.3", "1.8.9" }, filter.SelectedVersions);
    }

    [Fact]
    public void DeleteOrInstall_WithMultipleSelectedVersions_OpensFilteredVersionsTabInsteadOfInstalling()
    {
        using var scope = new TempAppDataScope();
        using var vm = CreateBrowser();
        vm.BrowserVersionFilter.SetVersions(["1.21.3", "1.8.9"]);
        vm.BrowserVersionFilter.SelectVersions(["1.21.3", "1.8.9"], notifyEvent: false);

        var pack = new ModrinthProjectItemViewModel
        {
            ProjectId = "1KVo5zza",
            Title = "Fabulously Optimized",
            ProjectType = "modpack",
            Source = ContentSource.Modrinth,
            IsInstalled = false
        };

        try
        {
            vm.DeleteOrInstallCommand.Execute(pack);

            Assert.True(vm.IsDetailsOpen);
            Assert.Same(pack, vm.SelectedProject);
            Assert.Equal("versions", vm.SelectedDetailTab);
            Assert.False(pack.IsInstalling);
        }
        finally
        {
            vm.CloseDetails();
        }
    }
}
