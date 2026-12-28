using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using CmlLib.Core;
using CmlLib.Core.FileExtractors;
using CmlLib.Core.Files;
using CmlLib.Core.Tasks;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.Tests;

public sealed class MinecraftGameInstallerTests
{
    [Fact]
    public void LauncherUsesZenithRuntimeAndGameDownloads()
    {
        using var scope = new TempAppDataScope();
        var launcher = MinecraftGameInstaller.CreateLauncher(new MinecraftPath(scope.Dir));
        Assert.IsType<MinecraftGameInstaller>(launcher.GameInstaller);
        Assert.DoesNotContain(launcher.FileExtractors, extractor => extractor is JavaFileExtractor);
        Assert.Contains(launcher.FileExtractors, extractor => extractor is AssetFileExtractor);
    }

    [Fact]
    public async Task LegacyAssetsWithSharedHashKeepAllResourceMappings()
    {
        using var scope = new TempAppDataScope();
        var first = Path.Combine(scope.Dir, "resources", "first");
        var second = Path.Combine(scope.Dir, "resources", "second");
        var file = new GameFile("first")
        {
            Path = Path.Combine(scope.Dir, "object"),
            Url = "http://resources.download.minecraft.net/asset",
            Hash = Convert.ToHexString(SHA1.HashData("asset"u8)),
            Size = 5,
            UpdateTask = [new FileCopyTask(first)]
        };
        int requests = 0;
        Uri? requested = null;
        using var client = new HttpClient(new ContentIntegrityTests.Handler(request =>
        {
            requests++;
            requested = request.RequestUri;
            return new(HttpStatusCode.OK) { Content = new StringContent("asset") };
        }));
        var installer = new MinecraftGameInstaller(client);
        GameFile[] files = [file, file with { UpdateTask = [new FileCopyTask(second)] }];
        await installer.Install(files, null, null, TestContext.Current.CancellationToken);
        Assert.Equal("asset", File.ReadAllText(first));
        Assert.Equal("asset", File.ReadAllText(second));
        File.Delete(second);
        await installer.Install(files, null, null, TestContext.Current.CancellationToken);
        Assert.Equal("asset", File.ReadAllText(second));
        Assert.Equal(1, requests);
        Assert.Equal("https", requested?.Scheme);
    }

    [Theory]
    [InlineData("bad!", 4)]
    [InlineData("ok", 4)]
    public async Task BadManifestDigestOrSizePreservesExistingJar(string body, long size)
    {
        using var scope = new TempAppDataScope();
        var target = Path.Combine(scope.Dir, "1.16.5.jar");
        File.WriteAllText(target, "previous");
        using var client = new HttpClient(new ContentIntegrityTests.Handler(_ =>
            new(HttpStatusCode.OK) { Content = new StringContent(body) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => ResilientDownloadService.DownloadCoreAsync(
            client, ["https://example.test/client.jar"], target, null, TestContext.Current.CancellationToken,
            maxRounds: 1, sha1Hex: Convert.ToHexString(SHA1.HashData("good"u8)), expectedSize: size));
        Assert.Equal("previous", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".part"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("partial jar")]
    public async Task BrokenLibraryWithoutHashIsRecoveredAfterCancellation(string previous)
    {
        using var scope = new TempAppDataScope();
        var target = Path.Combine(scope.Dir, "loader.jar");
        File.WriteAllText(target, previous);
        using var buffer = new MemoryStream();
        using (var jar = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            jar.CreateEntry("META-INF/MANIFEST.MF");
        var recovered = buffer.ToArray();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        int calls = 0;
        using var client = new HttpClient(new ContentIntegrityTests.Handler(_ =>
        {
            if (++calls == 1) stop.Cancel();
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(recovered) };
        }));
        var installer = new MinecraftGameInstaller(client);
        var file = new GameFile("loader") { Path = target, Url = "https://example.test/loader.jar" };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            installer.Install([file], null, null, stop.Token).AsTask());
        Assert.Equal(previous, File.ReadAllText(target));
        await installer.Install([file], null, null, TestContext.Current.CancellationToken);
        Assert.Equal(recovered, File.ReadAllBytes(target));
        await installer.Install([file], null, null, TestContext.Current.CancellationToken);
        Assert.Equal(2, calls);
    }
}
