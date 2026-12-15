using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Tests;

public class CatalogNavigationUnificationTests
{
    private static (NavigationViewModel Nav, ModpacksBrowserViewModel Browser) CreateNavigationHarness()
    {
        var instances = new InstanceService();
        var loaders = new ModLoaderService();
        var browser = new ModpacksBrowserViewModel(instances, loaders);
        var nav = new NavigationViewModel(() => null!, instances, loaders)
        {
            GetModpacksBrowser = () => browser,
            AutoReloadCatalog = false
        };
        browser.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModpacksBrowserViewModel.HasTargetInstance))
                nav.NotifyLaunchBarVisibilityChanged();
        };
        browser.OnProjectSelectedChanged = _ =>
        {
            if (nav.CurrentPage == LauncherNavPage.Modpacks)
                nav.RebuildActiveBreadcrumbs();
        };
        return (nav, browser);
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
    public void TabVisibility_ReflectsGlobalForgeOptiFineAndVanillaContexts()
    {
        using var scope = new TempAppDataScope();
        var (_, browser) = CreateNavigationHarness();
        using var _ = browser;

        // Global catalog: all tabs visible
        Assert.False(browser.HasTargetInstance);
        Assert.True(browser.IsModpacksTabVisible);
        Assert.True(browser.IsModsTabVisible);
        Assert.True(browser.IsShadersTabVisible);

        // Forge profile: modpacks hidden, mods & shaders visible
        var forge = CreateTestInstance(scope.Dir, "ForgeInst", "1.20.1", "Forge");
        browser.EnterInstanceContext(forge, "mod", reload: false);
        Assert.False(browser.IsModpacksTabVisible);
        Assert.True(browser.IsModsTabVisible);
        Assert.True(browser.IsShadersTabVisible);

        // OptiFine profile: modpacks & mods hidden, shaders visible
        var optifine = CreateTestInstance(scope.Dir, "OptiFineInst", "1.20.1", "OptiFine");
        browser.EnterInstanceContext(optifine, "shader", reload: false);
        Assert.False(browser.IsModpacksTabVisible);
        Assert.False(browser.IsModsTabVisible);
        Assert.True(browser.IsShadersTabVisible);

        // Vanilla profile: modpacks, mods & shaders hidden
        var vanilla = CreateTestInstance(scope.Dir, "VanillaInst", "1.21.1", "Vanilla");
        browser.EnterInstanceContext(vanilla, "resourcepack", reload: false);
        Assert.False(browser.IsModpacksTabVisible);
        Assert.False(browser.IsModsTabVisible);
        Assert.False(browser.IsShadersTabVisible);

        // Clearing context restores all tabs
        browser.ClearInstanceContext(reload: false);
        Assert.True(browser.IsModpacksTabVisible);
        Assert.True(browser.IsModsTabVisible);
        Assert.True(browser.IsShadersTabVisible);
    }

    [Fact]
    public void Breadcrumbs_GlobalAndInstanceCatalogPathsAndProjectClickPreservesContext()
    {
        using var scope = new TempAppDataScope();
        var (nav, browser) = CreateNavigationHarness();
        using var _ = browser;

        nav.NavigateToProfiles();
        nav.NavigateToModpacks();

        Assert.Equal(2, nav.Breadcrumbs.Count);
        Assert.Equal(L10n.T("nav_home"), nav.Breadcrumbs[0].Title);
        Assert.Equal(L10n.T("nav_catalog"), nav.Breadcrumbs[1].Title);
        Assert.True(nav.Breadcrumbs[1].IsLast);

        var inst = CreateTestInstance(scope.Dir, "Survival 1.20.1", "1.20.1", "Fabric");
        nav.NavigateToInstanceCatalog(inst, "mod", sourceInstanceTab: "Mods");

        Assert.Equal(3, nav.Breadcrumbs.Count);
        Assert.Equal(L10n.T("nav_home"), nav.Breadcrumbs[0].Title);
        Assert.Equal("Survival 1.20.1", nav.Breadcrumbs[1].Title);
        Assert.Equal(L10n.T("nav_catalog"), nav.Breadcrumbs[2].Title);
        Assert.True(nav.Breadcrumbs[2].IsLast);

        // Open a project inside profile catalog -> 4 breadcrumbs; clicking Catalog closes details but keeps TargetInstance
        browser.SelectedProject = new ModrinthProjectItemViewModel
        {
            ProjectId = "sodium",
            Title = "Sodium",
            Author = "jellysquid3"
        };

        Assert.Equal(4, nav.Breadcrumbs.Count);
        Assert.Equal("Survival 1.20.1", nav.Breadcrumbs[1].Title);
        Assert.Equal(L10n.T("nav_catalog"), nav.Breadcrumbs[2].Title);
        Assert.False(nav.Breadcrumbs[2].IsLast);
        Assert.Equal("Sodium", nav.Breadcrumbs[3].Title);
        Assert.True(nav.Breadcrumbs[3].IsLast);

        nav.NavigateToBreadcrumb(nav.Breadcrumbs[2]);

        Assert.Null(browser.SelectedProject);
        Assert.Same(inst, browser.TargetInstance);
        Assert.Equal(3, nav.Breadcrumbs.Count);
        Assert.Equal("Survival 1.20.1", nav.Breadcrumbs[1].Title);
        Assert.Equal(L10n.T("nav_catalog"), nav.Breadcrumbs[2].Title);
    }

    [Fact]
    public void NavigationHistory_ShowModpacksClearsContextAndBackForwardRestoresInstanceCatalog()
    {
        using var scope = new TempAppDataScope();
        var (nav, browser) = CreateNavigationHarness();
        using var _ = browser;

        var inst = CreateTestInstance(scope.Dir, "DataPackProfile", "1.20.4", "Fabric");
        var worldDir = Path.Combine(inst.Path, "saves", "WorldAlpha");
        Directory.CreateDirectory(worldDir);
        File.WriteAllText(Path.Combine(worldDir, "level.dat"), "stub");

        nav.NavigateToProfiles();
        nav.NavigateToInstanceCatalog(inst, "datapack", selectedWorld: "WorldAlpha", sourceInstanceTab: "Data Packs");

        Assert.Equal(LauncherNavPage.Modpacks, nav.CurrentPage);
        Assert.Equal(NavTransitionKind.DrillIn, nav.LastNavigationKind);
        Assert.Same(inst, browser.TargetInstance);
        Assert.Equal("datapack", browser.SelectedProjectType);
        Assert.Equal("WorldAlpha", browser.SelectedTargetWorld);
        Assert.True(browser.IsTargetDataPackMode);

        // Sidebar "Catalog" click resets profile context and pushes global catalog entry
        nav.ShowModpacksCommand.Execute(null);

        Assert.Equal(LauncherNavPage.Modpacks, nav.CurrentPage);
        Assert.Equal(NavTransitionKind.DrillOut, nav.LastNavigationKind);
        Assert.False(browser.HasTargetInstance);
        Assert.Null(browser.TargetInstance);
        Assert.Equal(2, nav.Breadcrumbs.Count);
        Assert.True(nav.CanGoBack);

        // GoBack restores instance catalog with same TargetInstance, content type, and world
        nav.GoBack();

        Assert.Equal(LauncherNavPage.Modpacks, nav.CurrentPage);
        Assert.Same(inst, browser.TargetInstance);
        Assert.Equal("datapack", browser.SelectedProjectType);
        Assert.Equal("WorldAlpha", browser.SelectedTargetWorld);
        Assert.True(browser.IsTargetDataPackMode);
        Assert.Equal(3, nav.Breadcrumbs.Count);
        Assert.True(nav.CanGoForward);

        // GoForward returns to global catalog
        nav.GoForward();

        Assert.Equal(LauncherNavPage.Modpacks, nav.CurrentPage);
        Assert.False(browser.HasTargetInstance);
        Assert.Null(browser.TargetInstance);
        Assert.Equal(2, nav.Breadcrumbs.Count);
    }

    [Fact]
    public void LaunchBarVisibility_HidesInInstanceCatalogAndRestoresInGlobalCatalog()
    {
        using var scope = new TempAppDataScope();
        var (nav, browser) = CreateNavigationHarness();
        using var _ = browser;

        var changedProps = new List<string?>();
        nav.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        nav.NavigateToProfiles();
        Assert.True(nav.IsLaunchBarVisible);

        nav.NavigateToModpacks();
        Assert.True(nav.IsLaunchBarVisible);

        var inst = CreateTestInstance(scope.Dir, "LaunchBarTest", "1.20.1", "Forge");
        changedProps.Clear();
        nav.NavigateToInstanceCatalog(inst, "mod", sourceInstanceTab: "Mods");

        Assert.False(nav.IsLaunchBarVisible);
        Assert.Contains(nameof(NavigationViewModel.IsLaunchBarVisible), changedProps);

        changedProps.Clear();
        nav.ShowModpacksCommand.Execute(null);

        Assert.True(nav.IsLaunchBarVisible);
        Assert.Contains(nameof(NavigationViewModel.IsLaunchBarVisible), changedProps);

        nav.GoBack();
        Assert.False(nav.IsLaunchBarVisible);
    }
}
