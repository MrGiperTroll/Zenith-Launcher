using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;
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

    [AvaloniaFact]
    public async Task InterruptedPackContinuesFromSameCardAndPartialPath()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService());
        using var card = SelectProjectWithoutRemoteLoad(browser, new ModrinthProjectItemViewModel
            { ProjectId = "pack", Title = "Pack", ProjectType = "modpack" });
        var paths = new List<string>();
        browser.DownloadService = new BlockingDownloadService((path, _, _) =>
        {
            paths.Add(path);
            File.WriteAllText(path + ".part", "partial");
            return Task.FromResult(false);
        });
        browser.InstallSelectedVersionCommand.Execute(new ModrinthProjectVersion
        {
            Id = "v1", VersionNumber = "1.2",
            Files = [new() { Filename = "test.mrpack", Url = "https://example.org/test.mrpack", IsPrimary = true }]
        });
        Assert.Equal(L10n.T("pack_manual_continue"), card.InstallButtonText);
        Assert.Equal(card.InstallButtonText, browser.ReinstallText);
        var restored = PackResumeStore.Read(new CatalogHit { ProjectId = "pack", ProjectType = "modpack" });
        Assert.NotNull(restored);
        Assert.Equal(paths[0], Path.Combine(restored.Directory, restored.FileName));
        browser.DeleteOrInstallCommand.Execute(card);
        Assert.Equal(2, paths.Count);
        Assert.Equal(paths[0], paths[1]);
        Assert.True(File.Exists(paths[1] + ".part"));
        Assert.False(card.IsInstalled);
    }

    private sealed class BlockingDownloadService(Func<string, string, CancellationToken, Task<bool>> handler) : ICatalogDownloadService
    {
        public Task<bool> DownloadAsync(IReadOnlyList<string> urls, string destination, string fileName, string? sha256,
            Action<string> status, CancellationToken token, int maxRounds = 2) => handler(destination, fileName, token);
    }

    private static ModrinthProjectItemViewModel SelectProjectWithoutRemoteLoad(ModpacksBrowserViewModel browser, ModrinthProjectItemViewModel project)
    {
        var flag = typeof(ModpacksBrowserViewModel).GetField("_isLoadingByProjectId", BindingFlags.Instance | BindingFlags.NonPublic)!;
        flag.SetValue(browser, true);
        try { browser.SelectedProject = project; }
        finally { flag.SetValue(browser, false); }
        return project;
    }

    [AvaloniaFact]
    public async Task MainAction_And_ConfirmReinstall_HandleNullSelectedVersionWithoutUnboundSelector()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var profile = new InstanceModel
        {
            Id = "p1", Name = "P1", Version = "1.21.4", LoaderType = "Fabric",
            Path = Directory.CreateDirectory(Path.Combine(scope.Dir, "instances", "P1")).FullName
        };

        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService());
        browser.EnterInstanceContext(profile, "resourcepack", reload: false);

        var card = SelectProjectWithoutRemoteLoad(browser, new ModrinthProjectItemViewModel
        {
            ProjectId = "rp-details", Title = "Details Pack", ProjectType = "resourcepack",
            IsInstalled = true, InstalledVersion = "1.0.0"
        });

        var allVersionsField = typeof(ModpacksBrowserViewModel).GetField("_allVersions", BindingFlags.Instance | BindingFlags.NonPublic)!;
        allVersionsField.SetValue(browser, new List<ModrinthProjectVersion>
        {
            new() { Id = "v1", VersionNumber = "1.0.0", GameVersions = ["1.20.1"] }
        });
        browser.VersionFilter = "non-matching-filter";
        Assert.Empty(browser.AllFilteredVersions);
        Assert.Null(browser.SelectedVersionForDetails);
        Assert.True(browser.IsDescriptionTab);

        browser.MainActionCommand.Execute(null);
        Assert.True(browser.IsVersionsTab);

        // ConfirmReinstall resolves matching installed version even if SelectedVersionForDetails is cleared.
        browser.ClearInstanceContext(reload: false);
        browser.VersionFilter = "";
        browser.SelectedProjectType = "modpack";
        var packCard = SelectProjectWithoutRemoteLoad(browser, new ModrinthProjectItemViewModel
        {
            ProjectId = "pack-details", Title = "Pack Details", ProjectType = "modpack",
            IsInstalled = true, InstalledVersion = "1.0.0"
        });
        var packDownloadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.DownloadService = new BlockingDownloadService((_, _, ct) =>
        {
            packDownloadStarted.TrySetResult(true);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(false);
        });
        allVersionsField.SetValue(browser, new List<ModrinthProjectVersion>
        {
            new()
            {
                Id = "pv1", VersionNumber = "1.0.0",
                Files = [new ModrinthVersionFile { Filename = "pack.mrpack", Url = "https://example.invalid/pack.mrpack", IsPrimary = true }]
            }
        });
        browser.CanConfirmReinstall = true;
        browser.SelectedVersionForDetails = null;

        browser.ConfirmReinstallCommand.Execute(null);

        Assert.True(await packDownloadStarted.Task.WaitAsync(TestContext.Current.CancellationToken));
        browser.CancelInstall(packCard);
    }

    [AvaloniaFact]
    public async Task NavigationBack_And_Breadcrumbs_CallCloseDetails_AndCancelOpenProjectByIdAsync()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var loaders = new ModLoaderService();
        var lookupEntered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var browser = new ModpacksBrowserViewModel(instances, loaders)
        {
            ProjectDetailsByIdReader = async (id, ct) =>
            {
                lookupEntered.TrySetResult(ct);
                await lookupRelease.Task.WaitAsync(ct);
                return (new ModrinthFullProject { Id = id, Title = "Slow Mod", ProjectType = "mod" }, false, []);
            }
        };
        var nav = new NavigationViewModel(() => null!, instances, loaders)
        {
            GetModpacksBrowser = () => browser,
            AutoReloadCatalog = false
        };
        browser.OnProjectSelectedChanged = _ =>
        {
            if (nav.CurrentPage == LauncherNavPage.Modpacks)
                nav.RebuildActiveBreadcrumbs();
        };

        nav.NavigateToModpacks();

        var openTask = browser.OpenProjectByIdAsync("slow-mod");
        var openToken = await lookupEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(browser.FullProjectBusy);

        // Simulate details opened, then navigate back via History.GoBack -> must call CloseDetails & cancel token
        SelectProjectWithoutRemoteLoad(browser, new ModrinthProjectItemViewModel { ProjectId = "slow-mod", Title = "Slow Mod" });
        browser.SelectedCompatibilityVersion = "1.21.4";
        nav.GoBack();

        Assert.True(openToken.IsCancellationRequested);
        Assert.Null(browser.SelectedProject);
        Assert.Empty(browser.SelectedCompatibilityVersion);
        Assert.False(browser.FullProjectBusy);

        lookupRelease.TrySetCanceled(openToken);
        await openTask;
        Assert.Null(browser.SelectedProject);
        Assert.Null(browser.FullProject);

        // Breadcrumb click also closes details completely
        SelectProjectWithoutRemoteLoad(browser, new ModrinthProjectItemViewModel { ProjectId = "sodium", Title = "Sodium" });
        browser.SelectedCompatibilityVersion = "1.21.4";
        var catalogCrumb = nav.Breadcrumbs.First(b => b.Title == L10n.T("nav_catalog"));
        nav.NavigateToBreadcrumb(catalogCrumb);
        Assert.Null(browser.SelectedProject);
        Assert.Empty(browser.SelectedCompatibilityVersion);
    }

    [AvaloniaFact]
    public async Task InstallCancellationRace_DoesNotClobberRestartedInstall_AndBlocksStaleProgress()
    {
        using var scope = new TempAppDataScope();
        using var progressCts = new CancellationTokenSource();
        var progressMessages = new List<string>();
        var progress = CatalogDownloadHelper.CreateDownloadProgress("demo.jar", msg => progressMessages.Add(msg), progressCts.Token);
        progressCts.Cancel();
        progress.Report(0.5);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(progressMessages);

        var instances = new InstanceService();
        var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int callIndex = 0;

        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService())
        {
            SelectedProjectType = "modpack",
            DownloadService = new BlockingDownloadService(async (dest, _, ct) =>
            {
                int current = Interlocked.Increment(ref callIndex);
                if (current == 1)
                {
                    firstEntered.TrySetResult(true);
                    await firstRelease.Task;
                    ct.ThrowIfCancellationRequested();
                    return false;
                }

                secondEntered.TrySetResult(true);
                await secondRelease.Task;
                return false;
            })
        };

        using var card = new ModrinthProjectItemViewModel
        {
            ProjectId = "race-pack", Title = "Race Pack", ProjectType = "modpack", Source = ContentSource.Modrinth
        };
        var version = new ModrinthProjectVersion
        {
            Id = "v1", VersionNumber = "1.0.0",
            Files = [new ModrinthVersionFile { Filename = "race.mrpack", Url = "https://example.invalid/race.mrpack", IsPrimary = true }]
        };

        SelectProjectWithoutRemoteLoad(browser, card);
        browser.DownloadVersionCommand.Execute(version);
        await firstEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(card.IsInstalling);

        browser.CancelInstall(card);
        Assert.False(card.IsInstalling);

        browser.InstallSelectedVersionCommand.Execute(version);
        await secondEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(card.IsInstalling);

        // Let first install unwind its finally block while second install is still active
        firstRelease.TrySetResult(true);
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(card.IsInstalling);

        secondRelease.TrySetResult(true);
        for (int i = 0; i < 50 && card.IsInstalling; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.False(card.IsInstalling);
    }

    [AvaloniaFact]
    public async Task GlobalCatalog_NonModpackInstallToSelectedProfile_DoesNotSetIsInstalledTrue()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("GlobalTarget", "1.21.4", "Vanilla");
        Assert.NotNull(profile);
        instances.SetSelectedInstance(profile!.Id);

        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService())
        {
            SelectedProjectType = "resourcepack",
            DownloadService = new StubCatalogDownloadService(_ => "zip-bytes"u8.ToArray())
        };
        var card = SelectProjectWithoutRemoteLoad(browser, new ModrinthProjectItemViewModel
        {
            ProjectId = "global-rp", Title = "Global RP", ProjectType = "resourcepack", Source = ContentSource.Modrinth
        });
        var version = new ModrinthProjectVersion
        {
            Id = "rp-v1", VersionNumber = "1.0.0",
            Files = [new ModrinthVersionFile { Filename = "global-rp.zip", Url = "https://example.invalid/global-rp.zip", IsPrimary = true }]
        };

        browser.DownloadVersionCommand.Execute(version);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        Assert.True(File.Exists(Path.Combine(profile.Path, "resourcepacks", "global-rp.zip")));
        Assert.False(card.IsInstalled);
    }

    [Fact]
    public async Task CurseForgeModpack_HasPackVersion_MatchesDisplayNameFileIdAndPrimaryFileName()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var profile = await instances.CreateInstanceAsync("CFPack", "1.20.1", "Forge");
        Assert.NotNull(profile);
        profile!.ModpackId = "777888";
        profile.ModpackSource = ContentSource.CurseForge;
        profile.ModpackVersion = "ATM9-0.3.2";

        var session = new CatalogProfileSession(instances);
        var project = new CatalogHit { ProjectId = "777888", ProjectType = "modpack", Source = ContentSource.CurseForge };

        var matchingDisplay = new ModrinthProjectVersion
        {
            Id = "54321", VersionNumber = "ATM9-0.3.2",
            Files = [new ModrinthVersionFile { Filename = "ATM9-0.3.2.zip", IsPrimary = true }]
        };
        var matchingFileId = new ModrinthProjectVersion
        {
            Id = "ATM9-0.3.2", VersionNumber = "Other",
            Files = [new ModrinthVersionFile { Filename = "other.zip", IsPrimary = true }]
        };
        var matchingLegacyFile = new ModrinthProjectVersion
        {
            Id = "99999", VersionNumber = "Display Name",
            Files = [new ModrinthVersionFile { Filename = "ATM9-0.3.2", IsPrimary = true }]
        };
        var mismatch = new ModrinthProjectVersion
        {
            Id = "11111", VersionNumber = "ATM9-0.3.1",
            Files = [new ModrinthVersionFile { Filename = "ATM9-0.3.1.zip", IsPrimary = true }]
        };

        Assert.True(session.HasPackVersion(project, matchingDisplay));
        Assert.True(session.HasPackVersion(project, matchingFileId));
        Assert.True(session.HasPackVersion(project, matchingLegacyFile));
        Assert.False(session.HasPackVersion(project, mismatch));
    }

    [Fact]
    public async Task FileListViewModel_ReadsProfileLocalRegistry_InsteadOfLegacyCache()
    {
        using var scope = new TempAppDataScope();
        var instDir = Path.Combine(scope.Dir, "instances", "RegInst");
        var modsDir = Directory.CreateDirectory(Path.Combine(instDir, "mods")).FullName;
        var dpDir = Directory.CreateDirectory(Path.Combine(instDir, "saves", "MyWorld", "datapacks")).FullName;

        File.WriteAllText(Path.Combine(modsDir, "sodium-1.jar"), "jar");
        File.WriteAllText(Path.Combine(modsDir, "other-2.jar.disabled"), "jar");
        File.WriteAllText(Path.Combine(modsDir, "cf-mod.jar"), "jar");
        File.WriteAllText(Path.Combine(dpDir, "dp.zip"), "zip");

        ContentInstalledRegistry.MarkInstalled(instDir, "AANobbMI", "sodium-1.jar", ContentSource.Modrinth);
        ContentInstalledRegistry.MarkInstalled(instDir, "987654", "other-2.jar", ContentSource.Modrinth);
        ContentInstalledRegistry.MarkInstalled(instDir, "238222", "cf-mod.jar", ContentSource.CurseForge);
        ContentInstalledRegistry.MarkInstalled(instDir, "dpId1", "dp.zip", ContentSource.Modrinth, "MyWorld");

        using var modsVm = new FileListViewModel("Mods", modsDir, supportsDisable: true, "", _ => { },
            [".jar"], kind: InstanceFileKind.Mod, instancePath: instDir);
        await modsVm.RefreshAsync();

        var sodium = Assert.Single(modsVm.Entries, e => e.Name == "sodium-1.jar");
        var other = Assert.Single(modsVm.Entries, e => e.Name == "other-2.jar.disabled");
        var cf = Assert.Single(modsVm.Entries, e => e.Name == "cf-mod.jar");
        Assert.Equal("AANobbMI", sodium.ModrinthProjectId);
        Assert.Equal("987654", other.ModrinthProjectId);
        Assert.Equal("", cf.ModrinthProjectId);

        using var dpVm = new FileListViewModel("Data Packs", dpDir, supportsDisable: false, "", _ => { },
            [".zip"], kind: InstanceFileKind.DataPack, instancePath: instDir);
        await dpVm.RefreshAsync();

        var dp = Assert.Single(dpVm.Entries, e => e.Name == "dp.zip");
        Assert.Equal("dpId1", dp.ModrinthProjectId);
    }

    [AvaloniaFact]
    public async Task AddToInstance_RefreshesTargetsAfterVersionsLoad_AndSyncsRemovalWithRegistry()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var instA = await instances.CreateInstanceAsync("InstA", "1.21.4", "Fabric");
        var instB = await instances.CreateInstanceAsync("InstB", "1.21.4", "Fabric");
        Assert.NotNull(instA);
        Assert.NotNull(instB);

        var modsA = Directory.CreateDirectory(Path.Combine(instA!.Path, "mods")).FullName;
        var modsB = Directory.CreateDirectory(Path.Combine(instB!.Path, "mods")).FullName;
        File.WriteAllText(Path.Combine(modsA, "coolmod-v3.jar"), "jar");
        File.WriteAllText(Path.Combine(modsB, "coolmod-v1.jar"), "jar");
        ContentInstalledRegistry.MarkInstalled(instB.Path, "cool-mod", "coolmod-v1.jar", ContentSource.Modrinth);

        var versionsGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService())
        {
            SelectedProjectType = "mod",
            AddVersionOptionsReader = async (_, ct) =>
            {
                await versionsGate.Task.WaitAsync(ct);
                return
                [
                    new AddVersionOption("v3", "3.0.0", "1.21.4 • Fabric", "coolmod-v3.jar",
                        "https://example.invalid/coolmod-v3.jar", ["1.21.4"], ["fabric"], IsAuto: false)
                ];
            }
        };

        using var card = new ModrinthProjectItemViewModel
        {
            ProjectId = "cool-mod", Slug = "cool-mod", Title = "Cool Mod",
            ProjectType = "mod", GameVersions = ["1.21.4"], Loaders = ["Fabric"], IsInstalled = true
        };

        browser.OpenAddToInstanceModal(card);
        Assert.Equal(2, browser.TargetInstances.Count);

        versionsGate.TrySetResult(true);
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(15, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            if (!browser.IsLoadingAddVersions && browser.TargetInstances.All(t => t.IsInstalled))
                break;
        }

        Assert.False(browser.IsLoadingAddVersions);
        Assert.All(browser.TargetInstances, t => Assert.True(t.IsInstalled));

        var targetB = browser.TargetInstances.Single(t => t.Instance.Id == instB.Id);
        await targetB.InstallCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(File.Exists(Path.Combine(modsB, "coolmod-v1.jar")));
        Assert.Empty(ContentInstalledRegistry.LoadMap(instB.Path));
        Assert.True(card.IsInstalled);

        // World installed in registry is detected by CheckIfProjectInstalledInInstance and removed by RemoveAndCheckRemainingAsync
        var skyMapDir = Directory.CreateDirectory(Path.Combine(instA.Path, "saves", "SkyMap")).FullName;
        File.WriteAllText(Path.Combine(skyMapDir, "level.dat"), "stub");
        ContentInstalledRegistry.MarkInstalled(instA.Path, "world-sky", "SkyMap", ContentSource.Modrinth);

        var session = new CatalogProfileSession(instances);
        var worldHit = new CatalogHit { ProjectId = "world-sky", Title = "Sky Map", ProjectType = "world", Source = ContentSource.Modrinth };
        Assert.True(InstanceContentService.CheckIfProjectInstalledInInstance(instA, worldHit, "world", null));
        Assert.False(await session.RemoveAndCheckRemainingAsync(worldHit, instA, "world", null, null));
        Assert.False(Directory.Exists(skyMapDir));
        Assert.Empty(ContentInstalledRegistry.LoadMap(instA.Path));

        browser.CloseAddToInstance();
    }

    [Fact]
    public async Task InstanceContentService_ScanWorlds_DetectsWorldScopedDatapacksFromRegistry()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var inst = await instances.CreateInstanceAsync("DPWorldProfile", "1.21.4", "Vanilla");
        Assert.NotNull(inst);

        var world1Dir = Directory.CreateDirectory(Path.Combine(inst!.Path, "saves", "World1")).FullName;
        var world2Dir = Directory.CreateDirectory(Path.Combine(inst.Path, "saves", "World2")).FullName;
        File.WriteAllText(Path.Combine(world1Dir, "level.dat"), "stub");
        File.WriteAllText(Path.Combine(world2Dir, "level.dat"), "stub");

        var dp1Dir = Directory.CreateDirectory(Path.Combine(world1Dir, "datapacks")).FullName;
        File.WriteAllText(Path.Combine(dp1Dir, "terralith-old.zip"), "zip");
        ContentInstalledRegistry.MarkInstalled(inst.Path, "dp-id", "terralith-old.zip", ContentSource.Modrinth, "World1");

        using var dpProject = new ModrinthProjectItemViewModel
        {
            ProjectId = "dp-id", Slug = "terralith", Title = "Terralith", ProjectType = "datapack"
        };

        var worlds = InstanceContentService.ScanSavesWorlds(inst, dpProject, Array.Empty<string>(), null, () => false);
        Assert.True(Assert.Single(worlds, w => w.FolderName == "World1").IsInstalled);
        Assert.False(Assert.Single(worlds, w => w.FolderName == "World2").IsInstalled);
    }
}
