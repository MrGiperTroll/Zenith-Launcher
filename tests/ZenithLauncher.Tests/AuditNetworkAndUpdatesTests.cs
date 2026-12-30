using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Models.Catalog;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.Tests;

public class AuditNetworkAndUpdatesTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    [Fact]
    public async Task ResilientDownloadService_RejectsPartialContentWithoutEtag()
    {
        using var scope = new TempAppDataScope();
        var file = Path.Combine(scope.Dir, "artifact.bin");
        var attempt = 0;
        using var http = new HttpClient(new StubHandler(_ =>
        {
            if (++attempt == 1)
            {
                var initial = new StringContent("abc");
                initial.Headers.ContentLength = 6;
                return new(HttpStatusCode.OK)
                {
                    Content = initial,
                    Headers = { ETag = new EntityTagHeaderValue("\"v1\"") }
                };
            }

            var partial = new StringContent("def");
            partial.Headers.ContentRange = new ContentRangeHeaderValue(3, 5, 6);
            return new(HttpStatusCode.PartialContent) { Content = partial };
        }));

        Task Run() => ResilientDownloadService.DownloadCoreAsync(
            http, ["https://example.test/artifact.bin"], file, null, TestContext.Current.CancellationToken, maxRounds: 1);

        await Assert.ThrowsAsync<EndOfStreamException>(Run);
        await Assert.ThrowsAsync<HttpRequestException>(Run);
        Assert.False(File.Exists(file));
    }

    [Theory]
    [InlineData("\"v2\"", false)]
    [InlineData("\"v1\"", true)]
    public async Task ResilientDownloadService_RejectsPartialContentWithMismatchedOrWeakEtag(string tagValue, bool isWeak)
    {
        using var scope = new TempAppDataScope();
        var file = Path.Combine(scope.Dir, "artifact.bin");
        var attempt = 0;
        using var http = new HttpClient(new StubHandler(_ =>
        {
            if (++attempt == 1)
            {
                var initial = new StringContent("abc");
                initial.Headers.ContentLength = 6;
                return new(HttpStatusCode.OK)
                {
                    Content = initial,
                    Headers = { ETag = new EntityTagHeaderValue("\"v1\"") }
                };
            }

            var partial = new StringContent("def");
            partial.Headers.ContentRange = new ContentRangeHeaderValue(3, 5, 6);
            return new(HttpStatusCode.PartialContent)
            {
                Content = partial,
                Headers = { ETag = new EntityTagHeaderValue(tagValue, isWeak) }
            };
        }));

        Task Run() => ResilientDownloadService.DownloadCoreAsync(
            http, ["https://example.test/artifact.bin"], file, null, TestContext.Current.CancellationToken, maxRounds: 1);

        await Assert.ThrowsAsync<EndOfStreamException>(Run);
        await Assert.ThrowsAsync<HttpRequestException>(Run);
        Assert.False(File.Exists(file));
    }

    [Theory]
    [InlineData("http://example.test/file.jar")]
    [InlineData("file:///C:/Windows/win.ini")]
    public async Task ResilientDownloadService_RejectsNonLoopbackHttpAndNonHttpSchemes(string url)
    {
        using var scope = new TempAppDataScope();
        var file = Path.Combine(scope.Dir, "blocked.bin");
        var calls = 0;
        using var http = new HttpClient(new StubHandler(_ =>
        {
            calls++;
            return new(HttpStatusCode.OK) { Content = new StringContent("bad") };
        }));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            ResilientDownloadService.DownloadCoreAsync(http, [url], file, null, TestContext.Current.CancellationToken, maxRounds: 1));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("http://example.test/downgraded.bin")]
    [InlineData("http://127.0.0.1/downgraded.bin")]
    public async Task ResilientDownloadService_BlocksHttpsToHttpRedirectDowngrade(string redirectTarget)
    {
        using var scope = new TempAppDataScope();
        var file = Path.Combine(scope.Dir, "downgrade.bin");
        using var http = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri!.Scheme == Uri.UriSchemeHttps)
            {
                return new(HttpStatusCode.Found)
                {
                    Headers = { Location = new Uri(redirectTarget) }
                };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent("should-not-download") };
        }));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            ResilientDownloadService.DownloadCoreAsync(http, ["https://example.test/file.bin"], file, null, TestContext.Current.CancellationToken, maxRounds: 1));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task ResilientDownloadService_AllowsLoopbackHttpDownload()
    {
        using var scope = new TempAppDataScope();
        var dest = Path.Combine(scope.Dir, "loopback.bin");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            using var stream = client.GetStream();
            var buf = new byte[1024];
            _ = await stream.ReadAsync(buf, TestContext.Current.CancellationToken);
            var body = "loopback-ok"u8.ToArray();
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, TestContext.Current.CancellationToken);
            await stream.WriteAsync(body, TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);

        var prevLoopback = ResilientDownloadService.AllowLoopbackForTests;
        ResilientDownloadService.AllowLoopbackForTests = true;
        try
        {
            await ResilientDownloadService.DownloadFileAsync(
                [$"http://127.0.0.1:{port}/asset.bin"], dest, ct: TestContext.Current.CancellationToken, maxRounds: 1);
        }
        finally
        {
            ResilientDownloadService.AllowLoopbackForTests = prevLoopback;
        }
        await serverTask;
        Assert.Equal("loopback-ok", await File.ReadAllTextAsync(dest, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResilientDownloadService_ShortExpectedSha256ThrowsInvalidDataAndDeletesValidator()
    {
        using var scope = new TempAppDataScope();
        var dest = Path.Combine(scope.Dir, "short-hash.bin");
        using var http = new HttpClient(new StubHandler(_ => new(HttpStatusCode.OK)
        {
            Content = new StringContent("payload"),
            Headers = { ETag = new EntityTagHeaderValue("\"v1\"") }
        }));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ResilientDownloadService.DownloadCoreAsync(http, ["https://example.test/short"], dest, "abcd", TestContext.Current.CancellationToken, maxRounds: 1));
        Assert.False(File.Exists(dest + ".part"));
        Assert.False(File.Exists(dest + ".part.validator"));
    }

    [Theory]
    [InlineData("https://cdn.modrinth.com/data/icon.png", true)]
    [InlineData("http://cdn.modrinth.com/data/icon.png", false)]
    [InlineData("https://localhost/icon.png", false)]
    [InlineData("https://127.0.0.1/icon.png", false)]
    [InlineData("https://169.254.169.254/latest/meta-data", false)]
    [InlineData("https://10.0.0.1/icon.png", false)]
    [InlineData("https://172.16.0.1/icon.png", false)]
    [InlineData("https://192.168.1.1/icon.png", false)]
    [InlineData("https://[::1]/icon.png", false)]
    [InlineData("https://[::ffff:127.0.0.1]/icon.png", false)]
    [InlineData("https://[fc00::1]/icon.png", false)]
    [InlineData("https://user:pass@cdn.modrinth.com/icon.png", false)]
    public void ModrinthApiService_IsSafePublicHttpsUrl_ValidatesSchemeAndHost(string url, bool expected)
    {
        Assert.Equal(expected, ModrinthApiService.IsSafePublicHttpsUrl(url, out _));
    }

    [Fact]
    public async Task ContentUpdateService_RejectsHttpDownloadUrlAndReservedFileNames()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        var instance = new InstanceModel { Path = scope.Dir, LoaderType = "Fabric", Version = "1.21.1" };
        var service = new ContentUpdateService(new StubHandler(_ => new(HttpStatusCode.OK)));
        var candidate = new ContentUpdateCandidate(
            Path.Combine(modsDir, "old.jar"), false, "proj", "ver", "old.jar", "2.0",
            "http://cdn.modrinth.com/mod.jar", "mod.jar", null, "Modrinth");

        var result = await service.ApplyUpdateAsync(instance, "mod", candidate, TestContext.Current.CancellationToken);
        Assert.False(result.Success);

        Assert.Null(ContentUpdateService.SanitizeFileName("CON"));
        Assert.Null(ContentUpdateService.SanitizeFileName("CON.jar"));
        Assert.Null(ContentUpdateService.SanitizeFileName("nul.txt"));
        Assert.Null(ContentUpdateService.SanitizeFileName("COM1"));
        Assert.Null(ContentUpdateService.SanitizeFileName("LPT9.jar"));
        Assert.Null(ContentUpdateService.SanitizeFileName("mod.jar:stream"));
        Assert.Null(ContentUpdateService.SanitizeFileName("mod.jar."));
        Assert.Null(ContentUpdateService.SanitizeFileName("mod.jar "));
        Assert.Equal("sodium-0.5.8.jar", ContentUpdateService.SanitizeFileName("sodium-0.5.8.jar"));
    }

    [Theory]
    [InlineData("1.2.0", "2.0.0", true)]
    [InlineData("2.0.0", "1.9.0", false)]
    [InlineData("1.10.0", "1.9.0", false)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11", true)]
    [InlineData("1.0.0-rc.2", "1.0.0-beta.11", false)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", true)]
    [InlineData("1.0.0-1", "1.0.0-alpha", true)]
    [InlineData("1.0.0-alpha+2", "1.0.0-alpha+7", false)]
    [InlineData("1.0.0-beta", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.0-beta", false)]
    [InlineData("Pack 1.0", "Pack 2.0", false)]
    public void ModpackUpdateService_IsDowngradeVersion_ChecksPureVersions(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, ModpackUpdateService.IsDowngradeVersion(candidate, current));
    }

    [Fact]
    public async Task ModpackUpdateService_ApplyUpdateAsync_RejectsHttpUrl()
    {
        using var scope = new TempAppDataScope();
        var instance = new InstanceModel { Name = "Pack", Path = scope.Dir, ModpackVersion = "1.0.0" };
        var update = new ModpackUpdateInfo("v2", "2.0.0", "pack.mrpack", "http://example.test/pack.mrpack", ContentSource.Modrinth, DateTime.UtcNow);
        using var instances = new InstanceService();
        var result = await ModpackUpdateService.ApplyUpdateAsync(instances, instance, update, ct: TestContext.Current.CancellationToken);
        Assert.False(result.Success);
    }

    [Fact]
    public void ModpackInstallerService_SanitizesReservedNamesAdsAndTrailingDots()
    {
        Assert.False(ModpackInstallerService.IsSafeEntryName("CON"));
        Assert.False(ModpackInstallerService.IsSafeEntryName("NUL.jar"));
        Assert.False(ModpackInstallerService.IsSafeEntryName("foo:bar"));
        Assert.False(ModpackInstallerService.IsSafeEntryName("pack."));
        Assert.False(ModpackInstallerService.IsSafeEntryName("pack "));
        Assert.True(ModpackInstallerService.IsSafeEntryName("normal-pack.jar"));

        Assert.Equal("_CON", ModpackInstallerService.SanitizeFileNameComponent("CON", "Modpack"));
        Assert.Equal("_nul.zip", ModpackInstallerService.SanitizeFileNameComponent("nul.zip", "Modpack"));
        Assert.Equal("pack_name", ModpackInstallerService.SanitizeFileNameComponent("pack:name. ", "Modpack"));
    }

    [Fact]
    public void JavaRuntimeService_ValidatesChecksumsHttpsAndEarlyAccessTags()
    {
        Assert.True(JavaRuntimeService.IsValidSha256Hex(new string('a', 64)));
        Assert.False(JavaRuntimeService.IsValidSha256Hex(null));
        Assert.False(JavaRuntimeService.IsValidSha256Hex("abcd"));
        Assert.False(JavaRuntimeService.IsValidSha256Hex(new string('g', 64)));
        Assert.True(JavaRuntimeService.IsHttpsUrl("https://api.adoptium.net/v3/file.zip"));
        Assert.False(JavaRuntimeService.IsHttpsUrl("http://api.adoptium.net/v3/file.zip"));
        Assert.True(JavaRuntimeService.IsEarlyAccessTag("jdk-25+1-ea-beta"));
        Assert.True(JavaRuntimeService.IsEarlyAccessTag("jdk-21.0.6+1-ea"));
        Assert.False(JavaRuntimeService.IsEarlyAccessTag("jdk-21.0.5+11"));
        Assert.False(JavaRuntimeService.IsEarlyAccessTag("jdk-21+1-release"));
        Assert.False(JavaRuntimeService.IsEarlyAccessTag("jdk8u432-b06"));
    }

    [Fact]
    public async Task GitHubUpdateService_RejectsDowngradeOversizedSumsAndVerifiesHashInScript()
    {
        var calls = 0;
        ProcessStartInfo? started = null;
        using var http = new HttpClient(new StubHandler(req =>
        {
            calls++;
            var url = req.RequestUri?.AbsoluteUri ?? "";
            if (url.EndsWith("/SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent(new string('a', 70 * 1024)),
                    RequestMessage = req
                };
            }
            return new(HttpStatusCode.OK) { RequestMessage = req };
        }));

        var svc = new GitHubUpdateService(http, http, psi => started = psi, () => true);

        var downgradeOk = await svc.DownloadAndApplyAsync(
            new UpdateCheckResult("v1.0.0", "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.0.0/ZenithLauncher_Setup_v1.0.0.exe", "", true),
            TestContext.Current.CancellationToken);
        Assert.False(downgradeOk);
        Assert.Equal(UpdateFailureKind.UntrustedUrl, svc.LastFailureKind);
        Assert.Equal(0, calls);

        var hugeSumsOk = await svc.DownloadAndApplyAsync(
            new UpdateCheckResult("v9.9.9", "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9/ZenithLauncher_Setup_v9.9.9.exe", "", true),
            TestContext.Current.CancellationToken);
        Assert.False(hugeSumsOk);
        Assert.Equal(UpdateFailureKind.ChecksumUnavailable, svc.LastFailureKind);
        Assert.Null(started);

        var expectedPs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var psi = GitHubUpdateService.BuildUpdaterProcessStartInfo(@"C:\temp\u.ps1", 10, @"C:\temp\s.exe", @"C:\app", @"C:\app\Zenith.exe", new string('b', 64));
        Assert.Equal(expectedPs, psi.FileName);
        Assert.Contains("-ExpectedSha256", psi.ArgumentList);
        Assert.Contains("SHA256]::Create()", GitHubUpdateService.UpdaterHelperScriptBody, StringComparison.Ordinal);
        Assert.Contains("$sha.ComputeHash($lease)", GitHubUpdateService.UpdaterHelperScriptBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoopbackCodeListener_ChecksStateFirstHandlesBadEncodingAndStalledClient()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var waitTask = LoopbackCodeListener.WaitForCallbackAsync(
            port, "expected", "<html><body>OK</body></html>", () => ready.TrySetResult(), cts.Token);

        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // 1. Stalled client sends nothing and disconnects after listener's 2s timeout.
        using (var stalled = new TcpClient())
        {
            await stalled.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
            // Send valid malformed request immediately after or let it close cleanly.
            await Task.Delay(2300, TestContext.Current.CancellationToken);
        }

        // 2. Malformed percent-encoding returns 400 and listener stays alive.
        var badEncResp = await SendRawHttpAsync(port, "GET /auth/callback?code=%ZZ&state=expected HTTP/1.1\r\nHost: localhost\r\n\r\n");
        Assert.Contains("400 Bad Request", badEncResp, StringComparison.Ordinal);

        // 3. Forged error with wrong state returns 404 and does not abort sign-in.
        var forgedErrResp = await SendRawHttpAsync(port, "GET /auth/callback?error=access_denied&state=wrong HTTP/1.1\r\nHost: localhost\r\n\r\n");
        Assert.Contains("404 Not Found", forgedErrResp, StringComparison.Ordinal);

        // 4. Valid callback succeeds.
        var okResp = await SendRawHttpAsync(port, "GET /auth/callback?code=ok123&state=expected HTTP/1.1\r\nHost: localhost\r\n\r\n");
        Assert.Contains("200 OK", okResp, StringComparison.Ordinal);

        var query = await waitTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("ok123", query["code"]);
    }

    [Theory]
    [InlineData("[::1]:25570", "::1", 25570)]
    [InlineData("[2001:db8::1]", "2001:db8::1", 25565)]
    [InlineData("::1", "::1", 25565)]
    [InlineData("play.example.com:25566", "play.example.com", 25566)]
    [InlineData("play.example.com", "play.example.com", 25565)]
    [InlineData("[::1", "", 25565)]
    public void MinecraftServerPinger_ParseHostPort_HandlesIpv6(string input, string expectedHost, int expectedPort)
    {
        var (host, port) = MinecraftServerPinger.ParseHostPort(input);
        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    [Fact]
    public async Task MinecraftServerPinger_PingAsync_TimesOutAgainstSlowlorisServer()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(stopCts.Token);
                using var stream = client.GetStream();
                var sink = new byte[256];
                _ = await stream.ReadAsync(sink, stopCts.Token);
                // Dribble 1 continuation byte every 150 ms to defeat per-read timeouts.
                for (var i = 0; i < 10; i++)
                {
                    await Task.Delay(150, stopCts.Token);
                    await stream.WriteAsync(new byte[] { 0x80 }, stopCts.Token);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
            {
                // Expected once the client cancels on overall timeout.
            }
        }, stopCts.Token);

        var sw = Stopwatch.StartNew();
        var result = await MinecraftServerPinger.PingAsync($"127.0.0.1:{port}", timeoutMs: 350);
        sw.Stop();
        stopCts.Cancel();
        await serverTask;

        Assert.Null(result);
        Assert.True(sw.ElapsedMilliseconds < 1400, $"Expected overall timeout, took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void ContentMetadataReader_SkipsOversizedZipMetadataWithoutCrash()
    {
        using var scope = new TempAppDataScope();
        var jarPath = Path.Combine(scope.Dir, "oversized.jar");
        using (var fs = File.Create(jarPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("fabric.mod.json");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("{\"name\":\"Huge\",\"description\":\"");
            writer.Write(new string('A', 2 * 1024 * 1024 + 1024));
            writer.Write("\"}");
        }

        var entryModel = new InstanceFileEntry { FullPath = jarPath, Kind = InstanceFileKind.Mod };
        ContentMetadataReader.Enrich(entryModel);
        Assert.Equal("oversized", entryModel.Title);
    }

    private static async Task<string> SendRawHttpAsync(int port, string rawRequest)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
        using var stream = client.GetStream();
        var reqBytes = Encoding.ASCII.GetBytes(rawRequest);
        await stream.WriteAsync(reqBytes, TestContext.Current.CancellationToken);
        var buf = new byte[4096];
        var read = await stream.ReadAsync(buf, TestContext.Current.CancellationToken);
        return Encoding.ASCII.GetString(buf, 0, read);
    }
}
