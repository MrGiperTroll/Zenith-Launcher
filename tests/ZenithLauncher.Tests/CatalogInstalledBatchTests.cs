using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public class CatalogInstalledBatchTests
{
    [Theory]
    [InlineData(ContentType.Mod, "", ".jar")]
    [InlineData(ContentType.DataPack, "My World", ".zip")]
    public void BatchPreservesSingleItemFilenameOwnershipAndWorldScope(ContentType type, string world, string ext)
    {
        using var scope = new TempAppDataScope();
        var folder = Directory.CreateDirectory(type.InstallFolder(scope.Dir, world)).FullName;
        File.WriteAllText(Path.Combine(folder, "same" + ext), "");
        File.WriteAllText(Path.Combine(folder, "solo" + ext + ".disabled"), "");
        var prefix = world.Length == 0 ? "" : $"world:{Uri.EscapeDataString(world)}:";
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            [prefix + "one"] = "same" + ext, [prefix + "two"] = "SAME" + ext,
            [prefix + "owned"] = "solo" + ext, ["world:other:else"] = "solo" + ext };
        ContentInstalledRegistry.SaveMap(scope.Dir, map);
        CatalogHit Hit(string id, string slug) => new() { ProjectId = id, Source = ContentSource.Modrinth, Slug = slug, ProjectType = type.ModrinthProjectType() };
        CatalogHit[] hits = [Hit("one", "same"), Hit("two", "same"), Hit("owned", "solo"), Hit("untracked", "solo")];
        var single = hits.Select(hit => ContentInstalledRegistry.ResolveFlags(scope.Dir, type, world, [hit])[0]).ToArray();
        Assert.Equal(new[] { false, false, true, false }, single);
        Assert.Equal(single, ContentInstalledRegistry.ResolveFlags(scope.Dir, type, world, hits));
    }

    [Fact]
    public void StaleWorkStopsBeforeDiskAndBetweenCards()
    {
        using var scope = new TempAppDataScope();
        var mods = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods"));
        File.WriteAllText(Path.Combine(mods.FullName, "found.jar"), "");
        CatalogHit hit = new() { ProjectId = "id", Slug = "found", ProjectType = "mod", Source = ContentSource.Modrinth };
        CatalogHit[] hits = [hit, hit, hit];
        // A read of this malformed registry would throw; stale work must never access it.
        File.WriteAllText(ContentInstalledRegistry.GetRegistryPath(scope.Dir), "malformed");
        Assert.Equal(new[] { false, false, false }, ContentInstalledRegistry.ResolveFlags(scope.Dir, ContentType.Mod, "", hits, () => true));
        ContentInstalledRegistry.SaveMap(scope.Dir, new());
        int polls = 0;
        Assert.Equal(new[] { true, false, false }, ContentInstalledRegistry.ResolveFlags(scope.Dir, ContentType.Mod, "", hits, () => ++polls > 2));
    }
}
