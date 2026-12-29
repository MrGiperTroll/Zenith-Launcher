using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public class PackRecoveryRegressionTests
{
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    [Fact]
    public async Task FailedPreparationCleansOnlyFreshUnusedSnapshots()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("Preflight", "1.20.1"))!;
        File.WriteAllText(Path.Combine(profile.Path, "first.txt"), "original");
        Directory.CreateDirectory(Path.Combine(profile.Path, "blocked.txt"));
        var backups = Directory.CreateDirectory(Path.Combine(profile.Path, ".zenith_backups", "modpack")).FullName;
        var old = Directory.CreateDirectory(Path.Combine(backups, "old-transaction")).FullName;
        File.WriteAllText(Path.Combine(old, "saved.txt"), "preserve");
        Assert.Throws<IOException>(() => PackUpdateJournal.Prepare(profile,
            new Dictionary<string, string?> { ["first.txt"] = null, ["blocked.txt"] = null }, TestContext.Current.CancellationToken));
        Assert.Equal(old, Assert.Single(Directory.GetDirectories(backups)));
        Assert.Equal("preserve", File.ReadAllText(Path.Combine(old, "saved.txt")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(profile.Path, "first.txt")));
        Assert.False(File.Exists(PackUpdateJournal.Marker(profile)));
    }
    [Fact]
    public async Task PendingRecoverySurvivesRejectedRenameAndDeleteThenRestartsSuccessfully()
    {
        using var scope = new TempAppDataScope();
        string path, live, marker;
        using (var instances = new InstanceService())
        {
            var profile = (await instances.CreateInstanceAsync("Pending", "1.20.1"))!;
            path = profile.Path;
            live = Path.Combine(path, "sample.txt");
            File.WriteAllText(live, "old");
            PackUpdateJournal.Prepare(profile, new Dictionary<string, string?> { ["sample.txt"] = Hash("new") },
                TestContext.Current.CancellationToken);
            marker = PackUpdateJournal.Marker(profile);
            File.WriteAllText(live, "user conflict");
        }
        using (var instances = new InstanceService())
        {
            var profile = Assert.Single(instances.GetInstances());
            Assert.False((await instances.RenameInstanceAsync(profile, "Renamed")).ok);
            Assert.Throws<IOException>(() => instances.DeleteInstance(profile.Id));
            Assert.Equal(path, profile.Path);
            Assert.True(Directory.Exists(path));
            Assert.True(File.Exists(marker));
            Assert.Equal("user conflict", File.ReadAllText(live));
            File.WriteAllText(live, "new");
        }
        using var restart = new InstanceService();
        var restored = Assert.Single(restart.GetInstances());
        Assert.Equal(path, restored.Path);
        Assert.Equal("old", File.ReadAllText(live));
        Assert.False(File.Exists(marker));
    }
    [Theory]
    [InlineData("config/prefs.ini", false)]
    [InlineData("mods/manual.jar", false)]
    [InlineData("resourcepacks/custom.zip", false)]
    [InlineData("mods/owned.jar", true)]
    public async Task PackConflictPreflightLeavesAllLiveFilesAndRegistryUntouched(string relative, bool disabled)
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("Personal", "1.20.1"))!;
        profile.ModpackVersion = "old"; instances.SaveInstance(profile);
        string live = Path.Combine(profile.Path, relative + (disabled ? ".disabled" : ""));
        Directory.CreateDirectory(Path.GetDirectoryName(live)!);
        File.WriteAllText(live, "user contents");
        string old = Path.Combine(profile.Path, "other.txt");
        File.WriteAllText(old, "original");
        ModpackUpdateService.SaveTrackedFiles(profile.Path, "old", disabled ? ["other.txt", relative] : ["other.txt"]);
        var extract = Directory.CreateDirectory(Path.Combine(scope.Dir, "archive")).FullName;
        var staged = Path.Combine(scope.Dir, "staged");
        File.WriteAllText(Path.Combine(extract, "modrinth.index.json"), """{"dependencies":{"minecraft":"1.21"},"files":[]}""");
        var incoming = Path.Combine(extract, "overrides", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(incoming)!);
        File.WriteAllText(incoming, "updated");
        var result = await ModpackUpdateService.ApplyExtractedArchiveAsync(instances, profile, extract, staged, "new",
            ct: TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Contains(Path.GetFileName(relative), result.Error!);
        Assert.Equal("old", profile.ModpackVersion);
        Assert.Equal("user contents", File.ReadAllText(live));
        Assert.Equal("original", File.ReadAllText(old));
        Assert.Equal("old", ModpackUpdateService.LoadTrackedFiles(profile.Path)!.Version);
        Assert.False(File.Exists(PackUpdateJournal.Marker(profile)));
        if (disabled) Assert.False(File.Exists(Path.Combine(profile.Path, relative)));
    }
    [Theory]
    [InlineData("1.20", "fabric", true)]
    [InlineData("1.21", "forge", true)]
    [InlineData("1.20", "forge", false)]
    public void CurseForgeFiltersRequireOneMatchingFileIndex(string version, string loader, bool expected)
    {
        using var project = System.Text.Json.JsonDocument.Parse("""
            {"latestFilesIndexes":[{"gameVersion":"1.20","modLoader":4},{"gameVersion":"1.21","modLoader":1}]}
            """);
        Assert.Equal(expected, CurseForgeApiService.MatchesFileFilters(project.RootElement, [version, "1.18"], [loader, "quilt"]));
    }
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task StartupRollsBackUncommittedUpdateAtEveryPublicationBoundary(int point)
    {
        using var scope = new TempAppDataScope();
        string game, id, marker;
        using (var instances = new InstanceService())
        {
            var profile = (await instances.CreateInstanceAsync("Restart", "1.20.1"))!;
            game = profile.Path; id = profile.Id;
            profile.ModpackVersion = "old"; instances.SaveInstance(profile);
            var mods = Directory.CreateDirectory(Path.Combine(game, "mods")).FullName;
            File.WriteAllText(Path.Combine(mods, "old.jar"), "original");
            marker = PackUpdateJournal.Marker(profile);
            PackUpdateJournal.Prepare(profile, new Dictionary<string, string?>
            {
                ["mods/old.jar"] = null, ["mods/new.jar"] = Hash("replacement")
            }, TestContext.Current.CancellationToken);
            if (point >= 1) File.Delete(Path.Combine(mods, "old.jar"));
            if (point >= 2) File.WriteAllText(Path.Combine(mods, "new.jar"), "replacement");
            if (point >= 3) { profile.ModpackVersion = "new"; instances.SaveInstance(profile); }
            // No cleanup or exception handler from the updater runs before a new launcher opens.
        }
        using var restart = new InstanceService();
        var restored = Assert.Single(restart.GetInstances(), p => p.Id == id);
        Assert.Equal("old", restored.ModpackVersion);
        Assert.Equal("original", File.ReadAllText(Path.Combine(game, "mods", "old.jar")));
        Assert.False(File.Exists(Path.Combine(game, "mods", "new.jar")));
        Assert.False(File.Exists(marker));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CorruptBackupOrUserEditBlocksStartupRecoveryWithoutDeletingAnything(bool corruptBackup)
    {
        using var scope = new TempAppDataScope();
        string marker, live;
        using (var instances = new InstanceService())
        {
            var p = (await instances.CreateInstanceAsync("Conflict", "1.20.1"))!;
            live = Path.Combine(p.Path, "sample.txt"); File.WriteAllText(live, "old");
            var backup = PackUpdateJournal.Prepare(p, new Dictionary<string, string?> { ["sample.txt"] = Hash("new") },
                TestContext.Current.CancellationToken);
            marker = PackUpdateJournal.Marker(p);
            File.WriteAllText(live, corruptBackup ? "new" : "user edit");
            if (corruptBackup) File.WriteAllText(Path.Combine(backup, "sample.txt"), "corrupt");
        }
        using var restart = new InstanceService();
        var profile = Assert.Single(restart.GetInstances());
        Assert.True(File.Exists(marker));
        Assert.Equal(corruptBackup ? "new" : "user edit", File.ReadAllText(live));
        Assert.Throws<IOException>(() => ((IInstanceService)restart).BeginProfileUse(profile));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"Files\":null}")]
    public void CorruptTrackingIsNotAnEmptyOwnershipRegistry(string contents)
    {
        using var scope = new TempAppDataScope();
        var tracking = Path.Combine(scope.Dir, ModpackUpdateService.TrackingFileName);
        Assert.Null(ModpackUpdateService.LoadTrackedFiles(scope.Dir));
        File.WriteAllText(tracking, contents);
        Assert.NotNull(Record.Exception(() => ModpackUpdateService.LoadTrackedFiles(scope.Dir)));
        Assert.Equal(contents, File.ReadAllText(tracking));
    }
}