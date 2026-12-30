using System;
using System.IO;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests.Plugins;

public class PluginFileSafetyTests
{
    private static string MakeTree(string parent, string name, string text)
    {
        var dir = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
        File.WriteAllText(Path.Combine(dir, "marker.txt"), text);
        return dir;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RelatedDirectoriesAreRejectedWithoutChangingEitherTree(bool childIsSource)
    {
        using var scope = new TempAppDataScope();
        var parent = MakeTree(scope.Dir, "parent", "parent");
        var child = MakeTree(parent, "child", "child");
        Assert.Throws<InvalidOperationException>(() => PluginHostFsOperations.MovePath(
            childIsSource ? child : parent, childIsSource ? parent : child));
        Assert.Equal("parent", File.ReadAllText(Path.Combine(parent, "marker.txt")));
        Assert.Equal("child", File.ReadAllText(Path.Combine(child, "marker.txt")));
    }

    [Fact]
    public void MoveReplacesOnlyTheIntendedSiblingWhenOverwriteIsAllowed()
    {
        using var scope = new TempAppDataScope();
        var source = MakeTree(scope.Dir, "mod", "replacement");
        var target = MakeTree(scope.Dir, "mods", "original");
        Assert.Throws<IOException>(() => PluginHostFsOperations.MovePath(source, target, false));
        Assert.Equal("original", File.ReadAllText(Path.Combine(target, "marker.txt")));
        PluginHostFsOperations.MovePath(source, target);
        Assert.False(Directory.Exists(source));
        Assert.Equal("replacement", File.ReadAllText(Path.Combine(target, "marker.txt")));
        Assert.Empty(Directory.GetDirectories(scope.Dir, ".zenith-move-*.bak"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedPublicationNeverDiscardsThePreviousTree(bool targetReappears)
    {
        using var scope = new TempAppDataScope();
        var source = MakeTree(scope.Dir, "source", "new");
        var target = MakeTree(scope.Dir, "destination", "old");
        var failure = Assert.Throws<IOException>(() => PluginHostFsOperations.MovePath(source, target, true, (_, dest) =>
        {
            Assert.False(Directory.Exists(dest));
            if (targetReappears) MakeTree(scope.Dir, "destination", "concurrent");
            throw new IOException("Simulated publication failure.");
        }));
        Assert.Equal("new", File.ReadAllText(Path.Combine(source, "marker.txt")));
        Assert.Equal(targetReappears ? "concurrent" : "old", File.ReadAllText(Path.Combine(target, "marker.txt")));
        var backups = Directory.GetDirectories(scope.Dir, ".zenith-move-*.bak");
        if (targetReappears)
        {
            var backup = Assert.Single(backups);
            Assert.Contains(backup, failure.Message);
            Assert.Equal("old", File.ReadAllText(Path.Combine(backup, "marker.txt")));
        }
        else Assert.Empty(backups);
    }

    [AvaloniaFact]
    public void ProtectedRecoveryFilesInheritPrimaryFilePolicy()
    {
        using var scope = new TempAppDataScope();
        var host = new PluginScopedHost("recovery-test", CreateTestHost(new InstanceService(), new FakeAccountService()),
            (_, _) => true, (_, _, _, _) => { }, isFullTrust: false);
        foreach (var primary in new[] { ZenithPaths.AccountsFilePath, ZenithPaths.ConfigFilePath, ZenithPaths.PluginsStateFilePath })
        {
            var backup = primary + "." + Guid.NewGuid().ToString("N") + ".bak";
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.WriteAllText(backup, "fixture");
            Assert.Throws<UnauthorizedAccessException>(() => host.ReadFileText(backup));
            Assert.Throws<UnauthorizedAccessException>(() => host.WriteFileText(backup, "changed"));
            Assert.Throws<UnauthorizedAccessException>(() => host.DeleteFile(backup));
            Assert.Equal("fixture", File.ReadAllText(backup));
        }
        var ordinaryBackup = Path.Combine(host.GetPluginDataDir("recovery-test"), "accounts.json.fixture.bak");
        host.WriteFileText(ordinaryBackup, "plugin data");
        Assert.Equal("plugin data", host.ReadFileText(ordinaryBackup));
    }
}
