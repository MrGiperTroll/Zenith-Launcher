using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.Tests.Plugins;

public sealed class PluginHttpDeadlineTests
{
    private static readonly TimeSpan LongBudget = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShortBudget = TimeSpan.FromMilliseconds(250);
    private const string Url = "https://example.org/asset";

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }

    private sealed class PausedBody : MemoryStream
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanSeek => false;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            Reading.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return 0;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StalledBodyHonorsBothIdleAndTotalBudget(bool shortIdle)
    {
        using var scope = new TempAppDataScope();
        var file = Path.Combine(scope.Dir, "previous.bin");
        await File.WriteAllTextAsync(file, "original", TestContext.Current.CancellationToken);
        using var body = new PausedBody();
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) })));
        var run = PluginHostHttpOperations.DownloadFileAsync(http, Url, file, LongBudget,
            shortIdle ? ShortBudget : LongBudget, shortIdle ? LongBudget : ShortBudget, TestContext.Current.CancellationToken);

        await body.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal("original", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(scope.Dir, "*.part"));
    }

    [Fact]
    public async Task CallerCancellationDuringBodyDoesNotPublish()
    {
        using var scope = new TempAppDataScope();
        var file = Path.Combine(scope.Dir, "unpublished.bin");
        using var body = new PausedBody();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) })));
        var run = PluginHostHttpOperations.DownloadFileAsync(http, Url, file, LongBudget, LongBudget, LongBudget, lifetime.Token);
        await body.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await lifetime.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(file));
        Assert.Empty(Directory.GetFiles(scope.Dir, "*.part"));
    }

    [Fact]
    public async Task HeaderDeadlineIsIndependentOfBodyBudget()
    {
        using var scope = new TempAppDataScope();
        var file = Path.Combine(scope.Dir, "no-headers.bin");
        using var http = new HttpClient(new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var run = PluginHostHttpOperations.DownloadFileAsync(http, Url, file, ShortBudget, LongBudget, LongBudget, TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(file));
        Assert.Empty(Directory.GetFiles(scope.Dir, "*.part"));
    }

    [Fact]
    public async Task ValidRelativeRedirectPublishesCompleteBody()
    {
        using var scope = new TempAppDataScope();
        var file = Path.Combine(scope.Dir, "asset.bin");
        var calls = 0;
        using var http = new HttpClient(new Handler((req, _) =>
        {
            calls++;
            if (req.RequestUri!.AbsolutePath == "/asset")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
                    { Headers = { Location = new Uri("/final", UriKind.Relative) } });
            Assert.Equal("/final", req.RequestUri.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        }));
        await PluginHostHttpOperations.DownloadFileAsync(http, Url, file, LongBudget, LongBudget, LongBudget, TestContext.Current.CancellationToken);
        Assert.Equal(2, calls);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(scope.Dir, "*.part"));
    }
}
