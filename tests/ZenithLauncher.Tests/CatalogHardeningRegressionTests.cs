using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public class CatalogHardeningRegressionTests
{
    [Theory]
    [InlineData("""{"logo": null}""", "")]
    [InlineData("""{"logo": "not-an-object"}""", "")]
    [InlineData("""{}""", "")]
    [InlineData("""{"logo": {"thumbnailUrl": "https://media.forgecdn.net/thumb.png", "url": "https://media.forgecdn.net/full.png"}}""", "https://media.forgecdn.net/thumb.png")]
    [InlineData("""{"logo": {"thumbnailUrl": null, "url": "https://media.forgecdn.net/full.png"}}""", "https://media.forgecdn.net/full.png")]
    public void CurseForgeExtractLogoUrl_HandlesNullNonObjectAndValidLogo(string json, string expected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(expected, CurseForgeApiService.ExtractLogoUrl(doc.RootElement));
    }

    [Theory]
    [InlineData("../../escape.zip", "escape.zip")]
    [InlineData(@"..\..\sub\world.zip", "world.zip")]
    [InlineData("..", "map.zip")]
    [InlineData("", "map.zip")]
    [InlineData("skyblock_v2.zip", "skyblock_v2.zip")]
    public void CatalogInstallCoordinator_SanitizeTempFileName_StripsTraversalSegments(string raw, string expected)
    {
        Assert.Equal(expected, CatalogInstallCoordinator.SanitizeTempFileName(raw, "map.zip"));
    }

    [Fact]
    public async Task ModrinthGetProjectVersionsAsync_PropagatesCancellationToken()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ModrinthApiService.GetProjectVersionsAsync("AANobbMI", cancellationToken: cts.Token));
    }

    private sealed class StubCatalogDownloadService(Func<string, byte[]> payloadForFile) : ICatalogDownloadService
    {
        public async Task<bool> DownloadAsync(IReadOnlyList<string> urls, string destination, string fileName, string? sha256,
            Action<string> status, CancellationToken token, int maxRounds = 2)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await File.WriteAllBytesAsync(destination, payloadForFile(fileName), token);
            return true;
        }
    }

    private static byte[] CreateWorldZipBytes(bool nestedFolder)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var prefix = nestedFolder ? "InnerWorld/" : "";
            var entry = zip.CreateEntry(prefix + "level.dat");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("stub-level-dat");
        }
        return ms.ToArray();
    }

    [Fact]
    public async Task ExtractWorldArchiveAsync_PublishesOnlyCompleteWorldsAndPreservesOccupiedNames()
    {
        using var scope = new TempAppDataScope();
        var saves = Directory.CreateDirectory(Path.Combine(scope.Dir, "saves")).FullName;
        var occupied = Path.Combine(saves, "SkyBlock");
        File.WriteAllText(occupied, "untouched");
        var archive = Path.Combine(scope.Dir, "world.zip");
        var token = TestContext.Current.CancellationToken;
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            zip.CreateEntry("README.txt");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CatalogInstallCoordinator.ExtractWorldArchiveAsync(archive, saves, "SkyBlock", token));
        Assert.Empty(Directory.GetDirectories(saves));
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            using var writer = new StreamWriter(zip.CreateEntry("Wrapped/level.dat").Open());
            writer.Write("world");
        }

        var worlds = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            CatalogInstallCoordinator.ExtractWorldArchiveAsync(archive, saves, "SkyBlock", token)));
        Assert.Equal(3, Directory.GetDirectories(saves).Length);
        Assert.Equal(3, worlds.Distinct().Count());
        Assert.All(worlds, world => Assert.Equal("world", File.ReadAllText(Path.Combine(world, "level.dat"))));
        Assert.Equal("untouched", File.ReadAllText(occupied));
    }

    [Fact]
    public async Task ExtractWorldArchiveAsync_ExtractsFlatAndNestedArchivesIntoUniqueSubfolders()
    {
        using var scope = new TempAppDataScope();
        var savesDir = Path.Combine(scope.Dir, "saves");
        var flatZip = Path.Combine(scope.Dir, "flat.zip");
        var nestedZip = Path.Combine(scope.Dir, "nested.zip");
        await File.WriteAllBytesAsync(flatZip, CreateWorldZipBytes(nestedFolder: false), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(nestedZip, CreateWorldZipBytes(nestedFolder: true), TestContext.Current.CancellationToken);

        var firstDir = await CatalogInstallCoordinator.ExtractWorldArchiveAsync(flatZip, savesDir, "SkyBlock", TestContext.Current.CancellationToken);
        var secondDir = await CatalogInstallCoordinator.ExtractWorldArchiveAsync(nestedZip, savesDir, "SkyBlock", TestContext.Current.CancellationToken);

        Assert.Equal("SkyBlock", Path.GetFileName(firstDir));
        Assert.Equal("SkyBlock (1)", Path.GetFileName(secondDir));
        Assert.True(File.Exists(Path.Combine(firstDir, "level.dat")));
        Assert.True(File.Exists(Path.Combine(secondDir, "level.dat")));
        Assert.False(File.Exists(Path.Combine(savesDir, "level.dat")));
    }

    [Fact]
    public async Task SelectedVersionWorldInstall_ExtractsToSavesSubfolderForSelectedAndTargetProfile()
    {
        using var scope = new TempAppDataScope();
        var instanceService = new InstanceService();
        var profile = await instanceService.CreateInstanceAsync("WorldProfile", "1.21.4", "Vanilla");
        Assert.NotNull(profile);
        instanceService.SetSelectedInstance(profile!.Id);

        var worldZip = CreateWorldZipBytes(nestedFolder: true);
        var downloads = new StubCatalogDownloadService(_ => worldZip);
        var completions = new List<CatalogInstallation>();
        var coordinator = new CatalogInstallCoordinator(
            instanceService,
            () => "",
            () => "1.21.4",
            () => "world",
            _ => { },
            () => { },
            completions.Add,
            downloads: downloads);

        var hit = new CatalogHit
        {
            ProjectId = "world-1",
            Title = "Sky Island",
            Slug = "sky-island",
            Author = "author",
            ProjectType = "world",
            Source = ContentSource.CurseForge
        };
        var version = new ModrinthProjectVersion
        {
            Id = "v1",
            VersionNumber = "1.0.0",
            Files = [new ModrinthVersionFile { Filename = "sky-island.zip", Url = "https://example.invalid/sky-island.zip", IsPrimary = true }]
        };

        await coordinator.InstallAsync(hit, version, TestContext.Current.CancellationToken);
        await coordinator.InstallToTargetAsync(hit, profile!, "1.21.4", "", version, TestContext.Current.CancellationToken);

        var savesDir = Path.Combine(profile!.Path, "saves");
        Assert.Empty(Directory.GetFiles(savesDir, "*.zip"));
        Assert.True(File.Exists(Path.Combine(savesDir, "Sky Island", "level.dat")));
        Assert.True(File.Exists(Path.Combine(savesDir, "Sky Island (1)", "level.dat")));
        Assert.Contains(completions, c => c.Destination == CatalogDestination.SelectedProfile);
        Assert.Contains(completions, c => c.Destination == CatalogDestination.TargetWorld);
        var map = ContentInstalledRegistry.LoadMap(profile.Path);
        Assert.True(map.ContainsKey("cf-world-1"));
    }

    [Fact]
    public void IsModpackProject_DetectsModpackFromProjectTypeAcrossTabs()
    {
        using var scope = new TempAppDataScope();
        var coordinator = new CatalogInstallCoordinator(
            new InstanceService(),
            () => "",
            () => "1.21.4",
            () => "mod",
            _ => { },
            () => { },
            _ => { });

        var modpackHit = new CatalogHit { ProjectId = "mp-1", Title = "Pack", ProjectType = "modpack", Source = ContentSource.Modrinth };
        var modHit = new CatalogHit { ProjectId = "mod-1", Title = "Mod", ProjectType = "mod", Source = ContentSource.Modrinth };

        Assert.True(coordinator.IsModpackProject(modpackHit));
        Assert.False(coordinator.IsModpackProject(modHit));
    }

    [Fact]
    public async Task SelectedProfileContentInstall_MarksInstalledInRegistry()
    {
        using var scope = new TempAppDataScope();
        var instanceService = new InstanceService();
        var profile = await instanceService.CreateInstanceAsync("PackProfile", "1.21.4", "Vanilla");
        Assert.NotNull(profile);
        instanceService.SetSelectedInstance(profile!.Id);

        var downloads = new StubCatalogDownloadService(_ => "zip-bytes"u8.ToArray());
        var completions = new List<CatalogInstallation>();
        var coordinator = new CatalogInstallCoordinator(
            instanceService,
            () => "",
            () => "1.21.4",
            () => "resourcepack",
            _ => { },
            () => { },
            completions.Add,
            downloads: downloads);

        var hit = new CatalogHit
        {
            ProjectId = "rp-1",
            Title = "Crisp Pack",
            Slug = "crisp-pack",
            Author = "author",
            ProjectType = "resourcepack",
            Source = ContentSource.Modrinth
        };
        var version = new ModrinthProjectVersion
        {
            Id = "v2",
            VersionNumber = "2.0.0",
            Files = [new ModrinthVersionFile { Filename = "crisp.zip", Url = "https://example.invalid/crisp.zip", IsPrimary = true }]
        };

        await coordinator.InstallAsync(hit, version, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(profile!.Path, "resourcepacks", "crisp.zip")));
        Assert.Contains(completions, c => c.Destination == CatalogDestination.SelectedProfile);
        var map = ContentInstalledRegistry.LoadMap(profile.Path);
        Assert.True(map.ContainsKey("rp-1"));
    }
}
