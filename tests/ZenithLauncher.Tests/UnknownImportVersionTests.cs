using System.IO;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.Tests;

public class UnknownImportVersionTests
{
    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{}")]
    public async Task CorruptVersionIsNotImportedAsAnUnrelatedRelease(string metadata)
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var root = Directory.CreateDirectory(Path.Combine(scope.Dir, "source", ".minecraft")).FullName;
        var version = Directory.CreateDirectory(Path.Combine(root, "versions", "broken")).FullName;
        File.WriteAllText(Path.Combine(version, "broken.json"), metadata);
        var matches = VanillaAndGenericImporter.ScanVanillaDir(root);
        Assert.Empty(Assert.Single(matches).McVersion);
        var result = await InstanceImportService.ImportAsync(service, root, ct: TestContext.Current.CancellationToken);
        Assert.Equal(0, result.Imported);
    }
}
