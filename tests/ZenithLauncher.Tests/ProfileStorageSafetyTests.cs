using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.Tests;

public class ProfileStorageSafetyTests
{
    [Theory]
    [InlineData("Shared", "shared_game")]
    [InlineData("Family", "families/1.21x")]
    public async Task SharedProfiles_SurviveReloadAndBothDeletePaths(string mode, string relative)
    {
        using var scope = new TempAppDataScope();
        File.WriteAllText(ZenithPaths.ConfigFilePath, JsonSerializer.Serialize(new { SelectedDirectoryMode = mode }));
        string first, second;
        using (var svc = new InstanceService())
        {
            var a = await svc.CreateInstanceAsync("Alpha", "1.21.1");
            var b = await svc.CreateInstanceAsync("Beta", "1.21.4");
            Assert.NotNull(a);
            Assert.NotNull(b);
            Assert.Equal(Path.GetFullPath(relative, scope.Dir), a.Path);
            Assert.Equal(a.Path, b.Path);
            first = a.Id;
            second = b.Id;
        }
        var sentinel = Path.Combine(scope.Dir, relative, "level.dat");
        File.WriteAllText(sentinel, "world");
        using (var svc = new InstanceService())
        {
            Assert.Equal(2, svc.GetInstances().Count);
            Assert.Equal(second, svc.SelectedInstanceId);
            svc.DeleteInstance(first);
            Assert.Equal(second, Assert.Single(svc.GetInstances()).Id);
            Assert.Equal("world", File.ReadAllText(sentinel));
            await svc.DeleteInstanceAsync(second);
            Assert.Equal("world", File.ReadAllText(sentinel));
        }
        using var reopened = new InstanceService();
        Assert.Empty(reopened.GetInstances());
    }

    [Fact]
    public async Task LegacyIndex_UsesIdsNotPathsAndPreservesDirectoryAliases()
    {
        using var scope = new TempAppDataScope();
        var path = Directory.CreateDirectory(Path.Combine(scope.Dir, "instances", "Old")).FullName;
        var sentinel = Path.Combine(path, "level.dat");
        File.WriteAllText(sentinel, "keep");
        var a = new { Id = "one", Name = "First", Path = path };
        var b = new { Id = "two", Name = "Second", Path = Path.Combine(path, ".") + Path.DirectorySeparatorChar };
        File.WriteAllText(Path.Combine(scope.Dir, "instances.json"), JsonSerializer.Serialize(new
        {
            Instances = new[] { a, b, a }, SelectedInstanceId = "one"
        }));
        using (var svc = new InstanceService())
        {
            Assert.Equal(new[] { "one", "two" }, svc.GetInstances().Select(i => i.Id));
            await svc.DeleteInstanceAsync("one");
            Assert.Equal("keep", File.ReadAllText(sentinel));
        }
        using var reopened = new InstanceService();
        Assert.Equal("two", Assert.Single(reopened.GetInstances()).Id);
    }

    [Fact]
    public async Task CopiedFolder_GetsPersistentIndependentIdentityAndActualPath()
    {
        using var scope = new TempAppDataScope();
        InstanceModel original;
        using (var svc = new InstanceService())
        {
            original = (await svc.CreateInstanceAsync("Original", "1.21.4"))!;
            await svc.SaveInstanceAsync(original);
        }
        var originalJson = Path.Combine(original.Path, "instance.json");
        var before = File.ReadAllText(originalJson);
        var copyPath = Directory.CreateDirectory(Path.Combine(scope.Dir, "instances", "Copy")).FullName;
        var copyJson = Path.Combine(copyPath, "instance.json");
        File.Copy(originalJson, copyJson);
        string newId;
        using (var svc = new InstanceService())
        {
            var byId = svc.GetInstances().ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
            var copy = Assert.Single(byId.Values, i => i.Path == copyPath);
            Assert.NotEqual(original.Id, copy.Id);
            newId = copy.Id;
            var saved = JsonSerializer.Deserialize<InstanceModel>(File.ReadAllText(copyJson));
            Assert.Equal(newId, saved?.Id);
            Assert.Equal(copyPath, saved?.Path);
        }
        using var reopened = new InstanceService();
        Assert.Contains(reopened.GetInstances(), i => i.Id == newId && i.Path == copyPath);
        reopened.DeleteInstance(newId);
        Assert.False(Directory.Exists(copyPath));
        Assert.Equal(before, File.ReadAllText(originalJson));
    }
}
