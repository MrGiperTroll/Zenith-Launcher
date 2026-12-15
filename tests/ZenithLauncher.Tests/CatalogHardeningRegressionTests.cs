using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public class CatalogHardeningRegressionTests
{
    [Theory]
    [InlineData("""{"logo": null}""", "")]
    [InlineData("""{"logo": "not-an-object"}""", "")]
    [InlineData("""{}""", "")]
    [InlineData("""{"logo": {"thumbnailUrl": "https://media.forgecdn.net/thumb.png", "url": "https://media.forgecdn.net/full.png"}}""", "https://media.forgecdn.net/thumb.png")]
    [InlineData("""{"logo": {"thumbnailUrl": null, "url": "https://media.forgecdn.net/full.png"}}""", "https://media.forgecdn.net/full.png")]
    public void CurseForgeExtractLogoUrl_HandlesNullNonObjectAndValidLogo(string json, string expected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(expected, CurseForgeApiService.ExtractLogoUrl(doc.RootElement));
    }

    [Theory]
    [InlineData("../../escape.zip", "escape.zip")]
    [InlineData(@"..\..\sub\world.zip", "world.zip")]
    [InlineData("..", "map.zip")]
    [InlineData("", "map.zip")]
    [InlineData("skyblock_v2.zip", "skyblock_v2.zip")]
    public void CatalogInstallCoordinator_SanitizeTempFileName_StripsTraversalSegments(string raw, string expected)
    {
        Assert.Equal(expected, CatalogInstallCoordinator.SanitizeTempFileName(raw, "map.zip"));
    }

    [Fact]
    public async Task ModrinthGetProjectVersionsAsync_PropagatesCancellationToken()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ModrinthApiService.GetProjectVersionsAsync("AANobbMI", cancellationToken: cts.Token));
    }
}
