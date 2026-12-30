using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Dialogs;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Tests;

public sealed class CatalogSelectionContractTests
{
    [AvaloniaFact]
    public async Task PinnedDatapackSurvivesDelayedOptionsAndNeverFallsBackToAuto()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var gate = new TaskCompletionSource<List<AddVersionOption>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService())
        {
            SelectedProjectType = "datapack",
            AddVersionOptionsReader = (_, ct) => gate.Task.WaitAsync(ct)
        };
        using var card = new ModrinthProjectItemViewModel
        {
            ProjectId = "dp", Title = "Datapack", ProjectType = "datapack"
        };
        var version = new ModrinthProjectVersion
        {
            Id = "older-than-limit", VersionNumber = "old", GameVersions = ["1.20.1"],
            Files = [new ModrinthVersionFile { Filename = "old.zip", Url = "https://example.invalid/old.zip", IsPrimary = true }]
        };
        browser.OpenAddToInstanceModalWithVersion(card, version);
        Assert.Equal(version.Id, browser.SelectedAddVersion!.Id);
        gate.SetResult(Enumerable.Range(1, 30).Select(i => new AddVersionOption(
            $"new-{i}", "old", "", $"new-{i}.zip", $"https://example.invalid/new-{i}.zip", ["1.21.1"], [])).ToList());
        for (int i = 0; i < 60 && browser.IsLoadingAddVersions; i++)
        {
            await Task.Delay(15, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.False(browser.IsLoadingAddVersions);
        Assert.Equal(version.Id, browser.SelectedAddVersion!.Id);
        Assert.Contains(browser.AvailableAddVersions, v => v.Id == version.Id);
        Assert.Equal("https://example.invalid/old.zip", browser.SelectedAddVersion.FileUrl);
    }

    [AvaloniaFact]
    public void ChangingDetailsFilterReplacesStaleSelectionAndBlocksEmptyResult()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService());
        using var card = new ModrinthProjectItemViewModel { ProjectId = "pack", Title = "Pack", ProjectType = "modpack" };
        var flag = typeof(ModpacksBrowserViewModel).GetField("_isLoadingByProjectId", BindingFlags.Instance | BindingFlags.NonPublic)!;
        flag.SetValue(browser, true);
        browser.SelectedProject = card;
        flag.SetValue(browser, false);
        var first = new ModrinthProjectVersion { Id = "forge", VersionNumber = "Forge build", Loaders = ["forge"] };
        var second = new ModrinthProjectVersion { Id = "fabric", VersionNumber = "Fabric build", Loaders = ["fabric"] };
        typeof(ModpacksBrowserViewModel).GetField("_allVersions", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(browser, new List<ModrinthProjectVersion> { first, second });
        browser.SelectedVersionForDetails = first;
        browser.SelectedFilterPlatform = "Fabric";
        Assert.Same(second, browser.SelectedVersionForDetails);
        browser.VersionFilter = "not-present";
        Assert.Null(browser.SelectedVersionForDetails);
        browser.MainActionCommand.Execute(null);
        Assert.True(browser.IsVersionsTab);
    }

    [Fact]
    public async Task QuickModpackInstallPassesSelectedGameAndLoaderAndDoesNotBroadenMissingVersion()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        int calls = 0;
        var operation = new CatalogInstallCoordinator(instances, () => "", () => "1.20.1", () => "modpack",
            _ => { }, () => { }, _ => Assert.Fail("Should not install"),
            resolveModrinthLatest: (_, game, loaders, _) =>
            {
                calls++;
                Assert.Equal("1.20.1", game);
                Assert.Equal(new[] { "fabric" }, loaders);
                return Task.FromResult<ModrinthVersionDownload?>(null);
            }, selectedLoaders: ["fabric"]);
        await operation.InstallAsync(new CatalogHit { ProjectId = "pack", ProjectType = "modpack", Source = ContentSource.Modrinth },
            null, TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
        Assert.Empty(instances.GetInstances());
    }

    [Fact]
    public void WorldsWithModrinthOnlyDoNotQueryCurseForge()
    {
        var query = new CatalogQuery(ContentSource.Modrinth, "world", "Relevance", "", "", [], "", [], "");
        var session = new CatalogSearchSession(query, null, (_, _, _) => throw new InvalidOperationException("Unexpected request"));
        Assert.False(session.HasMore);
    }

    [Theory]
    [InlineData("{\"dependencies\":{\"minecraft\":\"1.20.1\"}}", "Vanilla", "")]
    [InlineData("{\"dependencies\":{\"minecraft\":\"1.20.1\",\"fabric-loader\":\"0.16.0\"}}", "Fabric", "0.16.0")]
    [InlineData("{\"dependencies\":{\"minecraft\":\"1.20.1\",\"quilt-loader\":\"0.28.0\"}}", "Quilt", "0.28.0")]
    public void ManifestMetadataHasSameValidatedLoaderForImportAndCatalog(string manifest, string loader, string build)
    {
        using var doc = JsonDocument.Parse(manifest);
        var metadata = ModrinthPackImporter.ParseMetadata(doc.RootElement, "Pack");
        Assert.Equal(("Pack", "1.20.1", loader, build), metadata);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"dependencies\":{\"minecraft\":\"\"}}")]
    [InlineData("{\"dependencies\":{\"minecraft\":\"1.20.1\",\"fabric-loader\":\"1\",\"forge\":\"2\"}}")]
    public void InvalidManifestNeverInventsMinecraftVersionOrLoader(string manifest)
    {
        using var doc = JsonDocument.Parse(manifest);
        Assert.Throws<InvalidDataException>(() => ModrinthPackImporter.ParseMetadata(doc.RootElement, "Pack"));
    }
}
