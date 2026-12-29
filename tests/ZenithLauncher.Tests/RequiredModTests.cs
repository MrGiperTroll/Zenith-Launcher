using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public class RequiredModTests
{
    private static ModrinthVersionDownload Mod(string id, string dependency, string loader = "fabric", string pin = "") => new()
    {
        FileName = id + ".jar", Id = id + "-1", FileUrl = "https://example.test/" + id,
        GameVersions = ["1.21.4"], Loaders = [loader],
        Dependencies = [new() { ProjectId = dependency, DependencyType = "required", VersionId = pin },
            new() { ProjectId = "ignore", DependencyType = "optional" }]
    };

    [Theory]
    [InlineData("a.jar")]
    [InlineData("new-a.jar")]
    public async Task AmbiguousOwnedActiveAndDisabledPairIsNotReplaced(string filename)
    {
        using var scope = new TempAppDataScope();
        var mods = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        File.WriteAllText(Path.Combine(mods, "a.jar"), "active");
        File.WriteAllText(Path.Combine(mods, "a.jar.disabled"), "disabled");
        ContentInstalledRegistry.MarkInstalled(scope.Dir, "a", "a.jar", ContentSource.Modrinth);
        var candidate = new ModrinthVersionDownload { FileName = filename, FileUrl = "https://example.test/file" };
        var result = await RequiredModInstaller.InstallAsync(scope.Dir, ContentSource.Modrinth, "a", candidate,
            "", [], (_, _) => throw new InvalidOperationException(), (_, _, _) => throw new InvalidOperationException(),
            TestContext.Current.CancellationToken);
        Assert.Equal(ModInstallStatus.FileConflict, result.Status);
        Assert.Equal("active", File.ReadAllText(Path.Combine(mods, "a.jar")));
        Assert.Equal("disabled", File.ReadAllText(Path.Combine(mods, "a.jar.disabled")));
        Assert.False(Directory.Exists(Path.Combine(scope.Dir, ".zenith_backups")));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CollidingUserOrOtherProjectJarIsPreservedBeforeDownloads(bool anotherOwner)
    {
        using var scope = new TempAppDataScope();
        var mods = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        var live = Path.Combine(mods, "a.jar"); File.WriteAllText(live, "original");
        if (anotherOwner) ContentInstalledRegistry.MarkInstalled(scope.Dir, "other", "a.jar", ContentSource.Modrinth);
        var candidate = new ModrinthVersionDownload { FileName = "a.jar", FileUrl = "https://example.test/file" };
        var result = await RequiredModInstaller.InstallAsync(scope.Dir, ContentSource.Modrinth, "a", candidate,
            "", [], (_, _) => throw new InvalidOperationException(), (_, _, _) => throw new InvalidOperationException(),
            TestContext.Current.CancellationToken);
        Assert.Equal(ModInstallStatus.FileConflict, result.Status);
        Assert.Equal("original", File.ReadAllText(live));
        Assert.False(Directory.Exists(Path.Combine(scope.Dir, ".zenith_backups")));
    }
    [Theory]
    [InlineData("cycle", "Installed")]
    [InlineData("unresolved", "MissingRequiredDependency")]
    [InlineData("incompatible", "Incompatible")]
    [InlineData("pin", "Incompatible")]
    [InlineData("download", "DownloadFailed")]
    [InlineData("cancel", "Cancelled")]
    [InlineData("registry", "DownloadFailed")]
    public async Task RequiredTreePublishedOnlyAfterAllDownloads(string scenario, string expected)
    {
        using var scope = new TempAppDataScope();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var downloaded = new List<string>();
        var registry = ContentInstalledRegistry.GetRegistryPath(scope.Dir);
        if (scenario == "registry") Directory.CreateDirectory(registry);
        var deps = new Dictionary<string, ModrinthVersionDownload?>
        {
            ["b"] = Mod("b", "c"),
            ["c"] = scenario == "unresolved" ? null : Mod("c", "a", scenario == "incompatible" ? "forge" : "fabric",
                scenario == "pin" ? "a-2" : "")
        };
        var result = await RequiredModInstaller.InstallAsync(scope.Dir, ContentSource.Modrinth, "a", Mod("a", "b"),
            "1.21.4", ["fabric"], (dep, _) => Task.FromResult(deps[dep.ProjectId]), (file, destination, _) =>
            {
                downloaded.Add(file.FileName);
                File.WriteAllBytes(destination, [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00]);
                if (scenario == "cancel") cts.Cancel();
                return Task.FromResult(scenario != "download" || file.FileName != "b.jar");
            }, cts.Token);
        Assert.Equal(expected, result.Status.ToString());
        Assert.Empty(Directory.GetDirectories(scope.Dir, ".mod-install-*"));
        if (scenario == "cycle")
        {
            Assert.Equal(new[] { "c.jar", "b.jar", "a.jar" }, downloaded);
            Assert.Equal(2, result.Dependencies);
            Assert.Equal(3, ContentInstalledRegistry.LoadMap(scope.Dir).Count);
        }
        else
        {
            Assert.False(File.Exists(registry));
            Assert.Empty(Directory.GetFiles(scope.Dir, "*.jar", SearchOption.AllDirectories));
        }
    }
}
