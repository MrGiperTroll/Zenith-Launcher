using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.Services.Logs;

namespace ZenithLauncher.Tests;

public class InstanceEditorSessionTests
{
    [Fact]
    public void Settings_OnlyExplicitOverridesSurviveCapture()
    {
        var instance = new InstanceModel { RamMb = 1024, GameWidth = 800, JvmArgs = "old" };
        var edits = new InstanceSettingsSnapshot(true, "Custom", "  javaw.exe  ", false, "global",
            false, 4096, false, 1280, 720, true, true, false, true, false);
        edits.Apply(instance);
        Assert.Equal("javaw.exe", instance.CustomJavaPath);
        Assert.Equal("Custom", instance.JavaMode);
        Assert.Null(instance.RamMb);
        Assert.Null(instance.GameWidth);
        Assert.Null(instance.IsFullscreen);
        Assert.Null(instance.JvmArgs);

        (edits with { OverrideJava = false, OverrideMemory = true }).Apply(instance);
        Assert.Null(instance.JavaMode);
        Assert.Null(instance.CustomJavaPath);
        Assert.Equal(4096, instance.RamMb);
    }

    [Fact]
    public async Task Settings_FlushRetriesAfterTemporaryIndexLockWithoutAnotherEdit()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("Retry", "1.21.4", "Vanilla"))!;
        var edits = new InstanceSettingsSnapshot(false, "Recommended", "", false, "",
            true, 6789, false, 1280, 720, false, true, false, true, false);
        using var session = new InstanceSettingsSession(profile, instances, () => edits);
        var path = Path.Combine(scope.Dir, "instances.json");
        var before = File.ReadAllText(path);
        using (File.OpenRead(path))
            session.SaveSettings();
        Assert.Equal(before, File.ReadAllText(path));

        session.FlushSettings();
        using var reopened = new InstanceService();
        Assert.Equal(6789, Assert.Single(reopened.GetInstances()).RamMb);
    }

    [Fact]
    public async Task Versions_ReplacingBuildQueryKeepsAuditAndPrefersInstalledBuild()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = new InstanceModel { Version = "1.20.1", LoaderType = "Fabric", LoaderVersion = "0.15" };
        using var session = new InstanceVersionSession(profile, instances);
        var audit = session.BeginAudit(TestContext.Current.CancellationToken);
        var old = session.BeginLoaderQuery(TestContext.Current.CancellationToken);
        var current = session.BeginLoaderQuery(TestContext.Current.CancellationToken);
        Assert.True(old.IsCancellationRequested);
        Assert.False(session.IsCurrent(old));
        Assert.False(audit.IsCancellationRequested);
        var result = await session.GetBuildsAsync("1.20.1", "fabric",
            (_, _) => Task.FromResult(new List<string> { "0.16", "0.15" }), current);
        Assert.Equal("0.15", result.Preferred);
        session.Cancel();
        Assert.True(current.IsCancellationRequested);
        Assert.True(audit.IsCancellationRequested);
    }

    [Fact]
    public async Task Logs_ClearKeepsOffsetButResetReplaysHistory()
    {
        using var scope = new TempAppDataScope();
        var output = new List<LogLineItem>();
        var session = new InstanceLogSession(new InstanceModel { Path = scope.Dir }, output, _ => { });
        var logs = Directory.CreateDirectory(Path.Combine(scope.Dir, "logs"));
        var path = Path.Combine(logs.FullName, "latest.log");
        File.WriteAllText(path, "first\n");
        await session.RefreshAsync(false, false);
        Assert.Single(output);
        session.ClearLogs();
        File.AppendAllText(path, "second\n");
        await session.RefreshAsync(false, false);
        Assert.Equal("second", Assert.Single(output).Text);
        session.ResetLogState();
        await session.RefreshAsync(false, false);
        Assert.Equal(2, output.Count);
    }

    [Fact]
    public void Worlds_PackFolderQualifiesWithoutLevelDatAndDisabledZipStaysDisabled()
    {
        using var scope = new TempAppDataScope();
        Directory.CreateDirectory(Path.Combine(scope.Dir, "saves", "empty"));
        var folder = InstanceWorldContent.PackFolder(scope.Dir, "active");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "test.zip.disabled"), "");
        File.WriteAllText(Path.Combine(folder, "ignore.txt"), "");
        using var world = Assert.Single(InstanceWorldContent.ReadWorlds(scope.Dir));
        Assert.Equal("active", world.Name);
        var packs = new List<InstanceFileEntry>();
        Assert.True(InstanceWorldContent.ReadPacks(scope.Dir, world.Name, packs.Add));
        using var pack = Assert.Single(packs);
        Assert.False(pack.IsEnabled);
        Assert.Equal("test.zip.disabled", pack.Name);
    }
}
