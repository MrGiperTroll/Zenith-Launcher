using System.Net;
using System.Net.Http.Headers;
using Xunit;
using ZenithLauncher.Services;

namespace ZenithLauncher.Tests;

public class InterruptedDownloadTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryNeverSplicesDifferentFiles(bool changeMirror)
    {
        using var scope = new TempAppDataScope();
        var target = Path.Combine(scope.Dir, "Новая сборка.jar");
        File.WriteAllText(target, "previous");
        var first = true;
        using var client = new HttpClient(new ContentIntegrityTests.Handler(request =>
        {
            if (first)
            {
                first = false;
                var result = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("abc") };
                result.Content.Headers.ContentLength = 6;
                if (changeMirror) result.Headers.ETag = new EntityTagHeaderValue("\"1\"");
                return result;
            }
            if (request.Headers.Range == null)
                return new(HttpStatusCode.OK) { Content = new StringContent("uvwxyz") };
            var rest = new StringContent("xyz");
            rest.Headers.ContentRange = new ContentRangeHeaderValue(3, 5, 6);
            return new(HttpStatusCode.PartialContent) { Content = rest };
        }));
        Task Download(string url) => ResilientDownloadService.DownloadCoreAsync(client, [url], target, null,
            TestContext.Current.CancellationToken, maxRounds: 1);
        await Assert.ThrowsAsync<EndOfStreamException>(() => Download("https://first.test/file"));
        Assert.Equal("previous", File.ReadAllText(target));
        await Download(changeMirror ? "https://second.test/file" : "https://first.test/file");
        Assert.Equal("uvwxyz", File.ReadAllText(target));
    }
}
