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
    public async Task OptiFineMirrorConfirmation_PromptsOnceAndPersistsAcceptance()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        accounts.AddOfflineAccount("Tester");
        var inst = await instances.CreateInstanceAsync("OptiFineTest", "1.20.1", "OptiFine");
        Assert.NotNull(inst);

        var launchSvc = new FakeLaunchService { CompleteImmediately = true };
        var console = new ConsoleViewModel();
        var vm = new LaunchViewModel(launchSvc, accounts, instances, console)
        {
            GetSelectedInstance = () => inst,
            GetSelectedJavaMode = () => "Recommended"
        };

        int prompts = 0;
        vm.ConfirmOptiFineMirrorOverride = (_, _) =>
        {
            prompts++;
            return Task.FromResult(false);
        };

        Assert.False(await vm.LaunchGameWithArgsCoreAsync(null));
        Assert.Equal(1, prompts);
        Assert.False(vm.OptiFineMirrorWarningAccepted);
        Assert.Equal(0, launchSvc.LaunchCalls);

        vm.ConfirmOptiFineMirrorOverride = (_, _) =>
        {
            prompts++;
            return Task.FromResult(true);
        };

        Assert.True(await vm.LaunchGameWithArgsCoreAsync(null));
        Assert.Equal(2, prompts);
        Assert.True(vm.OptiFineMirrorWarningAccepted);
        Assert.Equal(1, launchSvc.LaunchCalls);

        // Second launch must not prompt again.
        Assert.True(await vm.LaunchGameWithArgsCoreAsync(null));
        Assert.Equal(2, prompts);
        Assert.Equal(2, launchSvc.LaunchCalls);

        var saved = new LauncherConfigData();
        vm.ApplyToConfig(saved);
        Assert.True(saved.OptiFineMirrorWarningAccepted);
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
