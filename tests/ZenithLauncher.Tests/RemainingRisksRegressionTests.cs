using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public sealed class RemainingRisksRegressionTests
{
    [Fact]
    public void LegacyPingParser_Parses14To16AndBetaFormats()
    {
        var modernLegacy = MinecraftServerPinger.ParseLegacyPingString("§1\0" + "61\0" + "1.5.2\0" + "§aClassic SMP\0" + "12\0" + "40");
        Assert.NotNull(modernLegacy);
        Assert.Equal("1.5.2", modernLegacy!.Version);
        Assert.Equal("Classic SMP", modernLegacy.Motd);
        Assert.Equal(12, modernLegacy.Online);
        Assert.Equal(40, modernLegacy.Max);

        var beta = MinecraftServerPinger.ParseLegacyPingString("§bOld Server§3§20");
        Assert.NotNull(beta);
        Assert.Equal("Old Server", beta!.Motd);
        Assert.Equal(3, beta.Online);
        Assert.Equal(20, beta.Max);

        Assert.Null(MinecraftServerPinger.ParseLegacyPingString("garbage"));
    }

    [Fact]
    public async Task MinecraftServerPinger_FallsBackToLegacy0xFe0x01()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var serverTask = Task.Run(async () =>
        {
            // 1. Modern handshake connection: close immediately so modern ping fails.
            using (var modernClient = await listener.AcceptTcpClientAsync(serverCts.Token))
            {
                await using var ms = modernClient.GetStream();
                var buf = new byte[128];
                _ = await ms.ReadAsync(buf, serverCts.Token);
            }

            // 2. Legacy 0xFE 0x01 connection: respond with 0xFF + UTF-16BE payload.
            using var legacyClient = await listener.AcceptTcpClientAsync(serverCts.Token);
            await using var ls = legacyClient.GetStream();
            var req = new byte[2];
            await ls.ReadExactlyAsync(req, serverCts.Token);
            if (req[0] == 0xFE && req[1] == 0x01)
            {
                const string text = "§1\060\01.5.1\0§eLegacy Test\07\050";
                var payload = Encoding.BigEndianUnicode.GetBytes(text);
                var resp = new byte[3 + payload.Length];
                resp[0] = 0xFF;
                resp[1] = (byte)(text.Length >> 8);
                resp[2] = (byte)(text.Length & 0xFF);
                Buffer.BlockCopy(payload, 0, resp, 3, payload.Length);
                await ls.WriteAsync(resp, serverCts.Token);
                await ls.FlushAsync(serverCts.Token);
            }
        }, serverCts.Token);

        try
        {
            var res = await MinecraftServerPinger.PingAsync($"127.0.0.1:{port}", timeoutMs: 2000);
            Assert.NotNull(res);
            Assert.Equal("1.5.1", res!.Version);
            Assert.Equal("Legacy Test", res.Motd);
            Assert.Equal(7, res.Online);
            Assert.Equal(50, res.Max);
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            try { await serverTask; } catch { }
        }
    }

    [AvaloniaFact]
    public async Task OptiFineMirrorConfirmation_BindsEveryApprovalToDownloadedBytes()
    {
        using var scope = new TempAppDataScope();
        var vm = new LaunchViewModel(new FakeLaunchService(), new FakeAccountService(), new InstanceService(), new ConsoleViewModel());
        var path = Path.Combine(scope.Dir, "fixture.jar");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(path, "fixture", token);
        var fingerprint = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("fixture"u8));
        var first = vm.ConfirmOptiFineArtifactAsync("1.20.1_HD_U_I6", fingerprint, token);
        Assert.True(vm.IsOptiFineConfirmOpen);
        Assert.Contains(fingerprint, vm.OptiFineArtifactDetails, StringComparison.Ordinal);
        vm.ConfirmOptiFineMirror();
        Assert.True(await first);
        var next = vm.ConfirmOptiFineArtifactAsync("1.20.1_HD_U_I6", fingerprint, token);
        Assert.False(next.IsCompleted);
        vm.CancelOptiFineMirror();
        Assert.False(await next);
        Assert.False(vm.IsOptiFineConfirmOpen);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Services.Launch.ModLoaderInstaller.OpenApprovedOptiFineArtifactAsync(path, "edition", null, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Services.Launch.ModLoaderInstaller.OpenApprovedOptiFineArtifactAsync(path, "edition", (_, _, _) => Task.FromResult(false), token));
        await using var lease = await Services.Launch.ModLoaderInstaller.OpenApprovedOptiFineArtifactAsync(
            path, "edition", (edition, hash, _) => Task.FromResult(edition == "edition" && hash == fingerprint), token);
        Assert.True(lease.CanRead);
    }

    [Fact]
    public void ParseHostPortWithFlag_DistinguishesExplicitAndDefaultPort()
    {
        var implicitPort = MinecraftServerPinger.ParseHostPortWithFlag("play.example.com");
        Assert.Equal("play.example.com", implicitPort.Host);
        Assert.Equal(25565, implicitPort.Port);
        Assert.False(implicitPort.HasExplicitPort);

        var explicitPort = MinecraftServerPinger.ParseHostPortWithFlag("play.example.com:25566");
        Assert.Equal("play.example.com", explicitPort.Host);
        Assert.Equal(25566, explicitPort.Port);
        Assert.True(explicitPort.HasExplicitPort);
    }
}
