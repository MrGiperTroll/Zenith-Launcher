using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Models.Catalog;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public class ContentIntegrityTests
{
    internal sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request));
    }

    [Fact]
    public async Task ParallelRegistryWritesSurviveRenameAndKeepWorldsAndProvidersSeparate()
    {
        using var scope = new TempAppDataScope();
        var root = Directory.CreateDirectory(Path.Combine(scope.Dir, "before")).FullName;
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() =>
            ContentInstalledRegistry.MarkInstalled(root, $"project{i}", $"{i}.jar"), TestContext.Current.CancellationToken)));
        foreach (var world in new[] { "one", "two" })
        foreach (var provider in new[] { ContentSource.Modrinth, ContentSource.CurseForge })
        {
            var folder = Directory.CreateDirectory(ContentType.DataPack.InstallFolder(root, world));
            var name = $"{world}-{provider}.zip";
            File.WriteAllText(Path.Combine(folder.FullName, name), "data");
            ContentInstalledRegistry.MarkInstalled(root, "123", name, provider, world);
        }
        var renamed = Path.Combine(scope.Dir, "after");
        Directory.Move(root, renamed);
        Assert.Equal(44, ContentInstalledRegistry.LoadMap(renamed).Count);
        Assert.True(ContentInstalledRegistry.IsMarkedInstalled(renamed, ContentType.DataPack, "one", "123", ContentSource.CurseForge));
        Assert.True(ContentInstalledRegistry.IsMarkedInstalled(renamed, ContentType.DataPack, "two", "123", ContentSource.Modrinth));
    }

    [Fact]
    public async Task OccupiedDestinationPreservesBothOriginals()
    {
        using var scope = new TempAppDataScope();
        var mods = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        var old = Path.Combine(mods, "a.jar");
        var dest = Path.Combine(mods, "b.jar");
        File.WriteAllText(old, "old");
        File.WriteAllText(dest, "other");
        Directory.CreateDirectory(ContentInstalledRegistry.GetRegistryPath(scope.Dir));
        var service = new ContentUpdateService(new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent("replacement") }));
        var candidate = new ContentUpdateCandidate(old, false, "abc", "2", "1", "2", "https://example.test/file", "b.jar", "", "Modrinth");
        var result = await service.ApplyUpdateAsync(new InstanceModel { Path = scope.Dir }, "mod", candidate, TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal("old", File.ReadAllText(old));
        Assert.Equal("other", File.ReadAllText(dest));
        Assert.Equal(2, Directory.GetFiles(mods).Length);
    }

    [Fact]
    public async Task RegistryFailureAfterPublicationRestoresPriorFile()
    {
        using var scope = new TempAppDataScope();
        var mods = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        var old = Path.Combine(mods, "a.jar");
        File.WriteAllText(old, "old");
        Directory.CreateDirectory(ContentInstalledRegistry.GetRegistryPath(scope.Dir));
        var service = new ContentUpdateService(new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent("replacement") }));
        var candidate = new ContentUpdateCandidate(old, false, "abc", "2", "1", "2", "https://example.test/file", "b.jar", "", "Modrinth");
        var result = await service.ApplyUpdateAsync(new InstanceModel { Path = scope.Dir }, "mod", candidate, TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal("old", File.ReadAllText(old));
        Assert.False(File.Exists(Path.Combine(mods, "b.jar")));
    }
    [Fact]
    public async Task ShortResponseAndNetworkFailureKeepPartialUntilRangeResume()
    {
        using var scope = new TempAppDataScope();
        var file = Path.Combine(scope.Dir, "result");
        int attempt = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            if (++attempt == 1)
            {
                var data = new StringContent("abc");
                data.Headers.ContentLength = 6;
                return new(HttpStatusCode.OK) { Content = data, Headers = { ETag = new EntityTagHeaderValue("\"v1\"") } };
            }
            Assert.Equal(3L, Assert.Single(request.Headers.Range!.Ranges).From);
            Assert.Equal("\"v1\"", request.Headers.IfRange!.ToString());
            if (attempt == 2) throw new HttpRequestException("offline");
            var rest = new StringContent("def");
            rest.Headers.ContentRange = new ContentRangeHeaderValue(3, 5, 6);
            return new(HttpStatusCode.PartialContent) { Content = rest, Headers = { ETag = new EntityTagHeaderValue("\"v1\"") } };
        }));
        Task Run() => ResilientDownloadService.DownloadCoreAsync(http, ["https://example.test/file"], file, null, TestContext.Current.CancellationToken, maxRounds: 1);
        await Assert.ThrowsAsync<EndOfStreamException>(Run);
        await Assert.ThrowsAsync<HttpRequestException>(Run);
        Assert.Equal("abc", File.ReadAllText(file + ".part"));
        await Run();
        Assert.Equal("abcdef", File.ReadAllText(file));
    }
}
