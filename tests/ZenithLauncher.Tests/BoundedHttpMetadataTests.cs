using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services;

namespace ZenithLauncher.Tests;

public class BoundedHttpMetadataTests
{
    private sealed class Handler(Func<HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(reply());
    }

    // No declared length: checking only Content-Length cannot pass this fixture.
    private sealed class UnmeasuredContent(int size) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(new byte[size]).AsTask();
    }

    [Theory]
    [InlineData("exchange", HttpStatusCode.OK)]
    [InlineData("refresh", HttpStatusCode.BadRequest)]
    [InlineData("profile", HttpStatusCode.OK)]
    public async Task ElyRejectsOversizeBodyEvenWithoutLength(string operation, HttpStatusCode status)
    {
        using var handler = new Handler(() => new HttpResponseMessage(status)
        {
            Content = new UnmeasuredContent(BoundedHttpText.AuthLimit + 1)
        });
        var auth = new ElyAuthService(handler);
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            if (operation == "exchange") await auth.ExchangeCodeForTokensAsync("dummy", ct);
            else if (operation == "refresh") await auth.RefreshTokensAsync("dummy", ct);
            else await auth.FetchUserInfoAsync("dummy", ct);
        });
    }

    [Theory]
    [InlineData("invalid_grant", true)]
    [InlineData("arbitrarySecret123", false)]
    public async Task ElyShowsOnlyKnownErrorCodes(string error, bool visible)
    {
        using var handler = new Handler(() => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { error }), Encoding.UTF8, "application/json")
        });
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ElyAuthService(handler).RefreshTokensAsync("dummy", TestContext.Current.CancellationToken));
        Assert.Equal(visible, ex.Message.Contains(error, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReleaseMetadataRejectsUnmeasuredOversizeResponse()
    {
        using var scope = new TempAppDataScope();
        using var http = new HttpClient(new Handler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new UnmeasuredContent(1024 * 1024 + 1)
        }));
        var result = await new GitHubUpdateService(http).CheckForUpdatesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UpdateCheckStatus.NetworkError, result.Status);
    }

    [Fact]
    public void UpdaterGetsActualLogLocationAsSeparateLiteralArgument()
    {
        using var scope = new TempAppDataScope();
        var args = GitHubUpdateService.BuildUpdaterProcessStartInfo("helper", 10, "setup", "install", "launcher").ArgumentList;
        int index = args.IndexOf("-LogPath");
        Assert.True(index >= 0);
        Assert.Equal(Path.Combine(scope.Dir, "launcher.log"), args[index + 1]);
    }

    [Theory]
    [InlineData("abc", "abc", true)]
    [InlineData("abc", "ABC", false)]
    [InlineData("abc", "", false)]
    public void CallbackStateRemainsExact(string value, string expected, bool matches)
        => Assert.Equal(matches, LoopbackCodeListener.FixedTimeStateEquals(value, expected));
}
