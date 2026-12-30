using System.Net;
using System.Net.Http.Headers;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.Tests;

public sealed class CatalogTransferBoundaryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RedirectedResumeUsesOnlyTheSavedFinalResource(bool changed)
    {
        using var scope = new TempAppDataScope();
        var dest = Path.Combine(scope.Dir, "asset");
        var origin = "https://example.test/entry";
        var original = new Uri("https://example.test/asset?temporary=one");
        var current = changed ? new Uri("https://example.test/asset?temporary=two") : original;
        File.WriteAllText(dest + ".part", "abc");
        var key = ResilientDownloadService.ResourceKey(original);
        Assert.DoesNotContain("temporary", key);
        File.WriteAllText(dest + ".part.validator", key + "\n\"1\"");
        int hits = 0;
        using var http = new HttpClient(new ContentIntegrityTests.Handler(req =>
        {
            if (++hits == 1)
            {
                Assert.Null(req.Headers.Range);
                return new(HttpStatusCode.Redirect) { Headers = { Location = current } };
            }
            Assert.Equal(current, req.RequestUri);
            if (changed)
            {
                Assert.Null(req.Headers.Range);
                return new(HttpStatusCode.OK) { Content = new StringContent("uvwxyz"), Headers = { ETag = new("\"1\"") } };
            }
            Assert.Equal(3L, Assert.Single(req.Headers.Range!.Ranges).From);
            return new(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent("def"u8.ToArray()) { Headers = { ContentRange = new ContentRangeHeaderValue(3, 5, 6) } },
                Headers = { ETag = new("\"1\"") }
            };
        }));
        await ResilientDownloadService.DownloadCoreAsync(http, [origin], dest, null, TestContext.Current.CancellationToken, maxRounds: 1);
        Assert.Equal(changed ? "uvwxyz" : "abcdef", File.ReadAllText(dest));
        Assert.Equal(2, hits);
    }

    [Fact]
    public void CachedFileCannotConsumeAnotherTransfersProgress()
    {
        using var prep = new Preparation(false, _ => { }).Enter();
        prep.Start(2, 200);
        prep.Receiving("a", 40, 40);
        prep.Done(100, "b");
        Assert.Equal(60, prep.RemainingBytes);
        prep.Receiving("a", 10, 10); // a retry from zero replaces previous in-flight progress
        Assert.Equal(90, prep.RemainingBytes);
        prep.Done(100, "a");
        Assert.Equal(0, prep.RemainingBytes);
    }

    [Fact]
    public async Task OwnedCatalogFilesAreReplaceableButOtherOwnersAndLocalFilesSurvive()
    {
        using var scope = new TempAppDataScope();
        var folder = Directory.CreateDirectory(Path.Combine(scope.Dir, "resourcepacks")).FullName;
        var dest = Path.Combine(folder, "same.zip");
        Task<bool> Install(string id, string body) => ContentInstalledRegistry.InstallFileAsync(scope.Dir, dest,
            id, ContentSource.Modrinth, "", p => { File.WriteAllText(p, body); return Task.FromResult(true); },
            TestContext.Current.CancellationToken);
        File.WriteAllText(dest, "manual");
        await Assert.ThrowsAsync<IOException>(() => Install("a", "x"));
        Assert.Equal("manual", File.ReadAllText(dest));
        File.Delete(dest);
        Assert.True(await Install("a", "first"));
        Assert.True(await Install("a", "new"));
        await Assert.ThrowsAsync<IOException>(() => Install("b", "bad"));
        Assert.Equal("new", File.ReadAllText(dest));
        Assert.Equal("same.zip", Assert.Single(ContentInstalledRegistry.LoadMap(scope.Dir)).Value);
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task FailedStagedTransferCleansItsOwnSidecarsButNotOtherFiles()
    {
        using var scope = new TempAppDataScope();
        var dest = Path.Combine(scope.Dir, "pack.zip");
        File.WriteAllText(dest + ".part", "reusable");
        var ok = await ContentInstalledRegistry.InstallFileAsync(scope.Dir, dest, "id", ContentSource.Modrinth, "", p =>
        {
            File.WriteAllText(p + ".part", "abandoned");
            File.WriteAllText(p + ".part.validator", "abandoned");
            return Task.FromResult(false);
        }, TestContext.Current.CancellationToken);
        Assert.False(ok);
        Assert.Equal(dest + ".part", Assert.Single(Directory.GetFiles(scope.Dir, "*.part*")));
    }

    [Fact]
    public async Task RegistryWriteFailureDoesNotPublishNewContent()
    {
        using var scope = new TempAppDataScope();
        Directory.CreateDirectory(ContentInstalledRegistry.GetRegistryPath(scope.Dir));
        var dest = Path.Combine(scope.Dir, "pack.zip");
        await Assert.ThrowsAnyAsync<Exception>(() => ContentInstalledRegistry.InstallFileAsync(scope.Dir, dest, "id",
            ContentSource.Modrinth, "", p => { File.WriteAllText(p, "data"); return Task.FromResult(true); },
            TestContext.Current.CancellationToken));
        Assert.False(File.Exists(dest));
        Assert.Empty(Directory.GetFiles(scope.Dir, ".zenith-*.tmp*"));
    }

    [Fact]
    public async Task IconTimeoutIncludesReadingBodyAfterHeaders()
    {
        using var http = new HttpClient(new ContentIntegrityTests.Handler(_ => new(HttpStatusCode.OK)
        { Content = new StreamContent(new StalledBody()) })) { Timeout = TimeSpan.FromMilliseconds(100) };
        Assert.Null(await ModrinthApiService.FetchAndCacheIconAsync("https://example.test/icon", http)
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    private sealed class StalledBody : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
