using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Launch;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public sealed class LegacyMultiplayerTests
{
    private const string Root = @"C:\Test User\libraries";
    private const string Old = Root + @"\com\mojang\authlib\2.1.28\authlib-2.1.28.jar";
    private const string Updated = Root + @"\com\mojang\authlib\2.2.30\authlib-2.2.30.jar";

    [Theory]
    [InlineData("1.16.4", AccountType.Offline, true)]
    [InlineData("1.16.5", AccountType.Offline, true)]
    [InlineData("1.16.3", AccountType.Offline, false)]
    [InlineData("1.17", AccountType.Offline, false)]
    [InlineData("1.16.5", AccountType.Microsoft, false)]
    [InlineData("1.16.5", AccountType.ElyBy, false)]
    public void ChangesOnlyTheAffectedClasspathEntry(string version, AccountType account, bool replace)
    {
        var args = $"-cp \"first.jar;{Old};last.jar\" main --path \"{Old}\"";
        var expected = $"-cp \"first.jar;{(replace ? Updated : Old)};last.jar\" main --path \"{Old}\"";
        Assert.Equal(expected, LegacyAuthlibCompatibility.Rewrite(args, Root, version, account));
        Assert.Equal(expected, LegacyAuthlibCompatibility.Rewrite(expected, Root, version, account));
    }

    [Fact]
    public async Task InvalidDownloadPreservesExistingFilesAndAllowsSinglePlayer()
    {
        using var scope = new TempAppDataScope();
        var old = Path.Combine(scope.Dir, @"com\mojang\authlib\2.1.28\authlib-2.1.28.jar");
        var target = Path.Combine(scope.Dir, @"com\mojang\authlib\2.2.30\authlib-2.2.30.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "existing");
        var args = $"-cp \"{old};game.jar\" main";
        using var handler = new InvalidJarHandler();
        using var http = new HttpClient(handler);
        Assert.Equal(args, await LegacyAuthlibCompatibility.PrepareAsync(args, scope.Dir, "1.16.5",
            AccountType.Offline, TestContext.Current.CancellationToken, http));
        Assert.Equal(1, handler.Calls);
        Assert.Equal("existing", File.ReadAllText(target));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LegacyAuthlibCompatibility.PrepareAsync(args, scope.Dir, "1.16.5",
                AccountType.Offline, new CancellationToken(true), http));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ServerListSendsProtocol754AndReadsOnlineCount()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var ping = MinecraftServerPinger.PingProfileAsync($"127.0.0.1:{port}", "1.16.5", ct);
        using var peer = await listener.AcceptTcpClientAsync(ct);
        await using var stream = peer.GetStream();
        var request = new byte[19];
        await stream.ReadExactlyAsync(request, ct);
        byte[] expected = [16, 0, 0xf2, 0x05, 9, .. "127.0.0.1"u8, (byte)(port >> 8), (byte)port, 1, 1, 0];
        Assert.Equal(expected, request);
        var json = Encoding.UTF8.GetBytes("""{"players":{"online":11,"max":25},"version":{"name":"1.16.5"}}""");
        byte[] response = [(byte)(json.Length + 2), 0, (byte)json.Length, .. json];
        await stream.WriteAsync(response, ct);
        var status = await ping;
        Assert.NotNull(status);
        Assert.Equal(11, status.Online);
        Assert.Equal(25, status.Max);
    }

    [Fact]
    public void DirectJoinUsesLegacyServerArguments() =>
        Assert.Equal("--server play.test.net --port 25577",
            LaunchViewModel.BuildQuickPlayMultiplayerArg("1.16.5", "play.test.net:25577"));

    private sealed class InvalidJarHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("https://libraries.minecraft.net/com/mojang/authlib/2.2.30/authlib-2.2.30.jar",
                request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[87497])
            });
        }
    }
}
