using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services;

namespace ZenithLauncher.Tests;

public class ProfileAndZipTests
{
    [Fact]
    public async Task InstanceService_CreateRenameDelete_MaintainsConsistentInstancesJson()
    {
        using var scope = new TempAppDataScope();
        var service = new InstanceService();

        // Create
        var created = await service.CreateInstanceAsync("Alpha Pack", "1.20.1", "Fabric", "0.16.9");
        Assert.NotNull(created);
        Assert.True(Directory.Exists(created!.Path));

        var instancesJsonPath = Path.Combine(scope.Dir, "instances.json");
        Assert.True(File.Exists(instancesJsonPath));

        // Rename
        var (ok, error) = await service.RenameInstanceAsync(created, "Beta Pack");
        Assert.True(ok, error);
        Assert.Equal("Beta Pack", created.Name);

        var reloadedText = await File.ReadAllTextAsync(instancesJsonPath, TestContext.Current.CancellationToken);
        using (var doc = JsonDocument.Parse(reloadedText))
        {
            var instancesProp = doc.RootElement.GetProperty("Instances");
            Assert.Equal(1, instancesProp.GetArrayLength());
            Assert.Equal("Beta Pack", instancesProp[0].GetProperty("Name").GetString());
        }

        // Verify no dangling .tmp files remain from atomic writes
        Assert.Empty(Directory.GetFiles(scope.Dir, "*.tmp"));

        // Delete
        await service.DeleteInstanceAsync(created.Id);
        Assert.Empty(service.GetInstances());
        Assert.False(Directory.Exists(created.Path));

        var afterDeleteText = await File.ReadAllTextAsync(instancesJsonPath, TestContext.Current.CancellationToken);
        using (var doc = JsonDocument.Parse(afterDeleteText))
        {
            var instancesProp = doc.RootElement.GetProperty("Instances");
            Assert.Equal(0, instancesProp.GetArrayLength());
        }
    }

    [Fact]
    public void SafeExtractZip_ExtractsValidArchive_AndRejectsZipSlipTraversal()
    {
        using var scope = new TempAppDataScope();
        var validZip = Path.Combine(scope.Dir, "valid.zip");
        var extractValidDir = Path.Combine(scope.Dir, "out_valid");

        using (var zip = ZipFile.Open(validZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("mods/hello.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("ok");
        }

        ZipHelper.SafeExtractZip(validZip, extractValidDir, overwriteFiles: true);
        var extractedFile = Path.Combine(extractValidDir, "mods", "hello.txt");
        Assert.True(File.Exists(extractedFile));
        Assert.Equal("ok", File.ReadAllText(extractedFile));

        // Malicious traversal entry escaping destination directory
        var evilZip = Path.Combine(scope.Dir, "evil.zip");
        var extractEvilDir = Path.Combine(scope.Dir, "nested", "out_evil");
        Directory.CreateDirectory(extractEvilDir);

        using (var zip = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../../pwned.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("escaped");
        }

        Assert.Throws<InvalidDataException>(() => ZipHelper.SafeExtractZip(evilZip, extractEvilDir, overwriteFiles: true));
        Assert.False(File.Exists(Path.Combine(scope.Dir, "pwned.txt")));
    }
}
