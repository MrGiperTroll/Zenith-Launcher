using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Dialogs;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Tests;

public class CatalogAuditRegressionTests
{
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

    private static byte[] CreateWorldZipBytes(bool nestedFolder, bool includeMacOsx = false, bool zipSlip = false)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (zipSlip)
            {
                using var evil = new StreamWriter(zip.CreateEntry("../../escape.txt").Open());
                evil.Write("bad");
                return ms.ToArray();
            }

            if (includeMacOsx)
            {
                using var junk = new StreamWriter(zip.CreateEntry("__MACOSX/._InnerWorld").Open());
                junk.Write("mac-metadata");
            }

            var prefix = nestedFolder ? "InnerWorld/" : "";
            using var writer = new StreamWriter(zip.CreateEntry(prefix + "level.dat").Open());
            writer.Write("stub-level-dat");
        }
        return ms.ToArray();
    }

    [Theory]
    [InlineData("datapack", 6945)]
    [InlineData("world", 17)]
    [InlineData("modpack", 4471)]
    [InlineData("mod", 6)]
    [InlineData("resourcepack", 12)]
    [InlineData("shader", 6552)]
    [InlineData("plugin", 5)]
    public void CurseForge_ResolveSearchClassId_MapsAllContentTypes(string projectType, int expectedClassId)
    {
        Assert.Equal(expectedClassId, CurseForgeApiService.ResolveSearchClassId(projectType));
    }

    [Fact]
    public async Task ExtractWorldArchiveAsync_IgnoresMacOsx_AndDeletesDestDirOnFailureOrCancel()
    {
        using var scope = new TempAppDataScope();
        var savesDir = Path.Combine(scope.Dir, "saves");

        var macZip = Path.Combine(scope.Dir, "mac_world.zip");
        await File.WriteAllBytesAsync(macZip, CreateWorldZipBytes(nestedFolder: true, includeMacOsx: true), TestContext.Current.CancellationToken);

        var extracted = await CatalogInstallCoordinator.ExtractWorldArchiveAsync(macZip, savesDir, "MacWorld", TestContext.Current.CancellationToken);
        Assert.Equal("MacWorld", Path.GetFileName(extracted));
        Assert.True(File.Exists(Path.Combine(extracted, "level.dat")));
        Assert.False(Directory.Exists(Path.Combine(extracted, "__MACOSX")));
        Assert.False(Directory.Exists(Path.Combine(extracted, "InnerWorld")));

        var evilZip = Path.Combine(scope.Dir, "evil.zip");
        await File.WriteAllBytesAsync(evilZip, CreateWorldZipBytes(nestedFolder: false, zipSlip: true), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CatalogInstallCoordinator.ExtractWorldArchiveAsync(evilZip, savesDir, "EvilWorld", TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(Path.Combine(savesDir, "EvilWorld")));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CatalogInstallCoordinator.ExtractWorldArchiveAsync(macZip, savesDir, "CancelledWorld", cts.Token));
        Assert.False(Directory.Exists(Path.Combine(savesDir, "CancelledWorld")));
    }

    [Fact]
    public async Task ModrinthWorldQuickInstall_ExtractsToSavesForSelectedAndTargetInstance()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("WorldProfile", "1.21.4", "Vanilla");
        Assert.NotNull(profile);
        instances.SetSelectedInstance(profile!.Id);

        var worldZip = CreateWorldZipBytes(nestedFolder: true, includeMacOsx: true);
        var downloads = new StubCatalogDownloadService(_ => worldZip);
        var completions = new List<CatalogInstallation>();
        var coordinator = new CatalogInstallCoordinator(
            instances,
            () => "",
            () => "1.21.4",
            () => "world",
            _ => { },
            () => { },
            completions.Add,
            downloads: downloads,
            resolveModrinthLatest: (id, gv, _, _) => Task.FromResult<ModrinthVersionDownload?>(new ModrinthVersionDownload
            {
                Id = "ver-1",
                VersionNumber = "1.2.0",
                FileName = "mr-skyblock.zip",
                FileUrl = "https://example.invalid/mr-skyblock.zip"
            }));

        var hit = new CatalogHit
        {
            ProjectId = "mr-world-1",
            Title = "MR SkyBlock",
            Slug = "mr-skyblock",
            ProjectType = "world",
            Source = ContentSource.Modrinth
        };

        await coordinator.InstallAsync(hit, selected: null, TestContext.Current.CancellationToken);
        await coordinator.InstallToTargetAsync(hit, profile, "1.21.4", "", selected: null, TestContext.Current.CancellationToken);

        var savesDir = Path.Combine(profile.Path, "saves");
        Assert.False(Directory.Exists(Path.Combine(profile.Path, "mods")) && Directory.GetFiles(Path.Combine(profile.Path, "mods")).Length > 0);
        Assert.Empty(Directory.GetFiles(savesDir, "*.zip"));
        Assert.True(File.Exists(Path.Combine(savesDir, "MR SkyBlock", "level.dat")));
        Assert.True(File.Exists(Path.Combine(savesDir, "MR SkyBlock (1)", "level.dat")));
        Assert.Contains(completions, c => c.Destination == CatalogDestination.SelectedProfile && c.Version == "1.2.0");
        Assert.Contains(completions, c => c.Destination == CatalogDestination.TargetWorld && c.Version == "1.2.0");
    }

    [Fact]
    public async Task CatalogProfileSession_WorldInstall_ExtractsIntoSavesAndRegistersFolder()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("SessionWorldProfile", "1.21.4", "Vanilla");
        Assert.NotNull(profile);

        var session = new CatalogProfileSession(instances);
        var downloads = new StubCatalogDownloadService(_ => CreateWorldZipBytes(nestedFolder: true));
        var hit = new CatalogHit
        {
            ProjectId = "session-world",
            Title = "Adventure Map",
            Slug = "adventure-map",
            ProjectType = "",
            Source = ContentSource.Modrinth
        };
        var pickedVersion = new AddVersionOption(
            "v1", "1.0", "1.21.4", "adventure-map.zip", "https://example.invalid/adventure-map.zip",
            ["1.21.4"], Array.Empty<string>(), IsAuto: false);

        await session.InstallAsync(hit, profile!, "world", world: null, pickedVersion, null, _ => { },
            TestContext.Current.CancellationToken, downloads: downloads);

        var savesDir = Path.Combine(profile!.Path, "saves");
        Assert.True(File.Exists(Path.Combine(savesDir, "Adventure Map", "level.dat")));
        Assert.False(File.Exists(Path.Combine(profile.Path, "mods", "adventure-map.zip")));
        Assert.Equal("Adventure Map", ContentInstalledRegistry.LoadMap(profile.Path)["session-world"]);
    }

    [Fact]
    public async Task AuthorProjectTypes_UseGlobalTabOnlyAsFallback_AndPropagateVersionAndSanitizedName()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("AuthorTarget", "1.21.4", "Fabric");
        Assert.NotNull(profile);
        instances.SetSelectedInstance(profile!.Id);

        var downloads = new StubCatalogDownloadService(_ => "pack-bytes"u8.ToArray());
        var completions = new List<CatalogInstallation>();
        var coordinator = new CatalogInstallCoordinator(
            instances,
            () => "",
            () => "1.21.4",
            () => "modpack",
            _ => { },
            () => { },
            completions.Add,
            downloads: downloads);

        var authorResourcePack = new CatalogHit
        {
            ProjectId = "rp-author",
            Title = "Author Pack",
            Slug = "author-pack",
            ProjectType = "resourcepack",
            Source = ContentSource.Modrinth
        };
        var version = new ModrinthProjectVersion
        {
            Id = "v-rp",
            VersionNumber = "2.4.0",
            Files = [new ModrinthVersionFile { Filename = "../../evil/pack.zip", Url = "https://example.invalid/pack.zip", IsPrimary = true }]
        };

        Assert.False(coordinator.IsModpackProject(authorResourcePack));
        await coordinator.InstallAsync(authorResourcePack, version, TestContext.Current.CancellationToken);

        var rpDir = Path.Combine(profile.Path, "resourcepacks");
        Assert.True(Directory.Exists(rpDir));
        var installedFile = Assert.Single(Directory.GetFiles(rpDir));
        Assert.StartsWith(rpDir, Path.GetFullPath(installedFile), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pack.zip", Path.GetFileName(installedFile));
        Assert.Equal("2.4.0", Assert.Single(completions).Version);

        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService())
        {
            SelectedProjectType = "modpack"
        };
        using var card = new ModrinthProjectItemViewModel
        {
            ProjectId = "rp-author",
            Title = "Author Pack",
            ProjectType = "resourcepack",
            Source = ContentSource.Modrinth
        };
        browser.DeleteOrInstallCommand.Execute(card);
        Assert.True(browser.IsAddToInstanceOpen);
        browser.CloseAddToInstance();
    }
}
