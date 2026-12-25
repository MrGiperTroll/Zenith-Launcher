using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class PluginJsAsyncAndNetworkTests
{
    [Fact]
    public async Task JsPluginTimers_ExecuteSafelyEnforceMinimumAndStopCompletelyOnUnload()
    {
        using var scope = new TempAppDataScope();
        using var manager = new PluginManager(new IPluginRuntime[] { new JsPluginRuntime() });
        manager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        manager.Initialize(CreateTestHost(new InstanceService(), new FakeAccountService()));

        var timerJs = Path.Combine(scope.Dir, "timer-test.js");
        await File.WriteAllTextAsync(timerJs, """
            export const manifest = {
                id: "timer-test",
                name: "Timer Cleanup Test",
                version: "1.0.0"
            };

            export function register(api) {
                let count = 0;
                api.timers.setTimeout(() => {
                    api.config.set("timeoutFired", true);
                }, 20);

                // Passing 10ms should still clamp cleanly to >= 500ms
                api.timers.setInterval(() => {
                    count++;
                    api.config.set("ticks", count);
                }, 10);
            }
            """, TestContext.Current.CancellationToken);

        Assert.True(await manager.InstallFromFileAsync(timerJs));

        // Before 300ms, clamped 500ms interval must not have ticked repeatedly
        await Task.Delay(220, TestContext.Current.CancellationToken);
        var hostCfgEarly = new PluginHostBridge(new InstanceService(), new FakeAccountService()).LoadPluginConfig("timer-test");
        Assert.True(hostCfgEarly.TryGetValue("timeoutFired", out var firedEl) && firedEl.GetBoolean());
        var earlyTicks = hostCfgEarly.TryGetValue("ticks", out var earlyEl) ? earlyEl.GetInt32() : 0;
        Assert.True(earlyTicks <= 1, $"Clamped interval must not fire rapidly (got {earlyTicks} ticks in 220ms).");

        // Wait for at least one clamped 500ms tick
        var tickDeadline = DateTime.UtcNow.AddSeconds(3);
        int ticks = 0;
        while (DateTime.UtcNow < tickDeadline)
        {
            var cfg = new PluginHostBridge(new InstanceService(), new FakeAccountService()).LoadPluginConfig("timer-test");
            ticks = cfg.TryGetValue("ticks", out var tEl) ? tEl.GetInt32() : 0;
            if (ticks >= 1)
                break;
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.True(ticks >= 1, "Interval should fire at least once after 500ms.");

        // Unload plugin -> record count -> ensure ZERO extra ticks occur afterward
        Assert.True(await manager.SetPluginEnabledAsync("timer-test", false));
        var cfgAtUnload = new PluginHostBridge(new InstanceService(), new FakeAccountService()).LoadPluginConfig("timer-test");
        int ticksAtUnload = cfgAtUnload.TryGetValue("ticks", out var uEl) ? uEl.GetInt32() : 0;

        await Task.Delay(800, TestContext.Current.CancellationToken);
        var cfgAfterWait = new PluginHostBridge(new InstanceService(), new FakeAccountService()).LoadPluginConfig("timer-test");
        int ticksAfterWait = cfgAfterWait.TryGetValue("ticks", out var aEl) ? aEl.GetInt32() : 0;
        Assert.Equal(ticksAtUnload, ticksAfterWait);

        var entry = Assert.Single(manager.Plugins);
        Assert.Null(entry.LastError);
        manager.Dispose();
    }

    [AvaloniaFact]
    public async Task PluginSystem_PingServerCallbackAndErrors_InvokeFourthArg()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        // Pick an ephemeral closed port by binding then stopping immediately
        int closedPort;
        using (var probeSocket = new TcpListener(IPAddress.Loopback, 0))
        {
            probeSocket.Start();
            closedPort = ((IPEndPoint)probeSocket.LocalEndpoint).Port;
        }

        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        var jsPath = Path.Combine(ZenithPaths.PluginsDir, "ping-cb-test.js");
        await File.WriteAllTextAsync(jsPath, $$"""
            export const manifest = {
                id: "ping-cb-test",
                name: "Ping Callback Test",
                version: "1.0.0",
                permissions: ["network"]
            };

            export function register(api) {
                api.minecraft.pingServer("127.0.0.1", {{closedPort}}, 250, (res) => {
                    api.config.set("cbResult", res);
                }).then((pRes) => {
                    api.config.set("promiseResult", pRes);
                });
            }
            """, TestContext.Current.CancellationToken);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        var host = CreateTestHost(instances, accounts);
        manager.Initialize(host);

        var entry = Assert.Single(manager.Plugins);
        Assert.True(await manager.SetPluginEnabledAsync(entry.Id, true));
        entry = Assert.Single(manager.Plugins);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        System.Text.Json.JsonElement? cbResult = null;
        System.Text.Json.JsonElement? promiseResult = null;
        while (DateTime.UtcNow < deadline)
        {
            var cfg = host.LoadPluginConfig("ping-cb-test");
            if (cfg.TryGetValue("cbResult", out var c) && cfg.TryGetValue("promiseResult", out var p))
            {
                cbResult = c;
                promiseResult = p;
                break;
            }
            await Task.Delay(40, TestContext.Current.CancellationToken);
        }

        Assert.NotNull(cbResult);
        Assert.NotNull(promiseResult);
        Assert.False(cbResult!.Value.GetProperty("online").GetBoolean());
        Assert.False(cbResult.Value.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(cbResult.Value.GetProperty("error").GetString()));
        Assert.False(promiseResult!.Value.GetProperty("online").GetBoolean());
        Assert.Null(entry.LastError);
    }

    [AvaloniaFact]
    public async Task PluginSystem_HttpRequestAndDownload_NonBlockingWithHeadersAnd4xx()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(serverCts.Token); }
                catch { break; }

                _ = Task.Run(async () =>
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    {
                        var ms = new MemoryStream();
                        var buffer = new byte[4096];
                        int headerEnd = -1;
                        int expectedTotal = -1;

                        while (true)
                        {
                            int read = await stream.ReadAsync(buffer, serverCts.Token);
                            if (read <= 0) break;
                            ms.Write(buffer, 0, read);
                            var current = Encoding.UTF8.GetString(ms.ToArray());
                            if (headerEnd < 0)
                            {
                                var idx = current.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                                if (idx >= 0)
                                {
                                    headerEnd = idx + 4;
                                    int contentLength = 0;
                                    foreach (var hLine in current[..idx].Split("\r\n"))
                                    {
                                        if (hLine.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                                            int.TryParse(hLine["Content-Length:".Length..].Trim(), out int len))
                                        {
                                            contentLength = len;
                                        }
                                    }
                                    expectedTotal = headerEnd + contentLength;
                                }
                            }
                            if (headerEnd >= 0 && ms.Length >= expectedTotal)
                                break;
                        }

                        if (ms.Length == 0) return;
                        var raw = Encoding.UTF8.GetString(ms.ToArray());
                        var firstLine = raw.Split("\r\n")[0];
                        string response;
                        if (firstLine.Contains("/post-check", StringComparison.Ordinal))
                        {
                            var bodyIdx = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                            var reqBody = bodyIdx >= 0 ? raw[(bodyIdx + 4)..] : string.Empty;
                            bool hasHeader = raw.Contains("X-Zenith-Test: magic-42", StringComparison.OrdinalIgnoreCase);
                            var payload = $"{{\"hasHeader\":{(hasHeader ? "true" : "false")},\"echo\":{reqBody}}}";
                            response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(payload)}\r\nConnection: close\r\n\r\n{payload}";
                            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), serverCts.Token);
                        }
                        else if (firstLine.Contains("/missing", StringComparison.Ordinal))
                        {
                            const string payload = "{\"err\":\"not-found\"}";
                            response = $"HTTP/1.1 404 Not Found\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(payload)}\r\nConnection: close\r\n\r\n{payload}";
                            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), serverCts.Token);
                        }
                        else if (firstLine.Contains("/asset.bin", StringComparison.Ordinal))
                        {
                            var bytes = "ZENITH-ASSET-BYTES"u8.ToArray();
                            var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
                            await stream.WriteAsync(Encoding.UTF8.GetBytes(header), serverCts.Token);
                            await stream.WriteAsync(bytes, serverCts.Token);
                        }
                    }
                }, serverCts.Token);
            }
        }, serverCts.Token);

        try
        {
            var prevLoopback = PluginHostHttpOperations.AllowLoopbackForTests;
            PluginHostHttpOperations.AllowLoopbackForTests = true;
            try
            {
                Directory.CreateDirectory(ZenithPaths.PluginsDir);
                var jsPath = Path.Combine(ZenithPaths.PluginsDir, "http-modern.js");
            await File.WriteAllTextAsync(jsPath, $$"""
                export const manifest = {
                    id: "http-modern",
                    name: "HTTP Modern Test",
                    version: "1.0.0",
                    permissions: ["network"]
                };

                export function register(api) {
                    api.http.request({
                        url: "http://127.0.0.1:{{port}}/post-check",
                        method: "POST",
                        headers: { "X-Zenith-Test": "magic-42" },
                        body: { ping: 7 }
                    }).then((res) => {
                        api.config.set("postRes", res);
                    });

                    api.http.request({
                        url: "http://127.0.0.1:{{port}}/missing",
                        method: "GET"
                    }).then((res) => {
                        api.config.set("notFoundRes", res);
                    });

                    const target = api.fs.join(api.fs.dataDir(), "sub", "downloaded.bin");
                    api.http.download("http://127.0.0.1:{{port}}/asset.bin", target)
                        .then((savedPath) => {
                            api.config.set("downloadedPath", savedPath);
                            api.config.set("downloadedContent", api.fs.readText(savedPath));
                        });
                }
                """, TestContext.Current.CancellationToken);

            using var manager = new PluginManager();
            manager.TrustConfirmationHandler = _ => Task.FromResult(true);
            var host = CreateTestHost(instances, accounts);
            manager.Initialize(host);

            var entry = Assert.Single(manager.Plugins);
            Assert.True(await manager.SetPluginEnabledAsync(entry.Id, true));

            var deadline = DateTime.UtcNow.AddSeconds(6);
            Dictionary<string, System.Text.Json.JsonElement>? finalCfg = null;
            while (DateTime.UtcNow < deadline)
            {
                var cfg = host.LoadPluginConfig("http-modern");
                if (cfg.ContainsKey("postRes") && cfg.ContainsKey("notFoundRes") && cfg.ContainsKey("downloadedContent"))
                {
                    finalCfg = cfg;
                    break;
                }
                await Task.Delay(40, TestContext.Current.CancellationToken);
            }

            Assert.NotNull(finalCfg);
            var postRes = finalCfg!["postRes"];
            Assert.True(postRes.GetProperty("ok").GetBoolean());
            Assert.Equal(200, postRes.GetProperty("status").GetInt32());
            Assert.Contains("\"hasHeader\":true", postRes.GetProperty("body").GetString());
            Assert.Contains("\"ping\":7", postRes.GetProperty("body").GetString());

            var notFoundRes = finalCfg["notFoundRes"];
            Assert.False(notFoundRes.GetProperty("ok").GetBoolean());
            Assert.Equal(404, notFoundRes.GetProperty("status").GetInt32());
            Assert.Equal("{\"err\":\"not-found\"}", notFoundRes.GetProperty("body").GetString());

                Assert.Equal("ZENITH-ASSET-BYTES", finalCfg["downloadedContent"].GetString());
            }
            finally
            {
                PluginHostHttpOperations.AllowLoopbackForTests = prevLoopback;
            }
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            try { await serverTask; } catch { }
        }
    }

    [AvaloniaFact]
    public async Task SyncHttpGet_ReleasesEngineLockDuringIo_AndAsyncHttpCancelsOnUnload()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var inst = await instances.CreateInstanceAsync("HttpLockProfile", "1.21.1", "Fabric");
        Assert.NotNull(inst);

        var syncRequestArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSyncResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asyncRequestArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asyncClientDisconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = new CancellationTokenSource();

        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(serverCts.Token); }
                catch { break; }

                _ = Task.Run(async () =>
                {
                    using (client)
                    using (var stream = client.GetStream())
                    {
                        var buf = new byte[4096];
                        int read = await stream.ReadAsync(buf, serverCts.Token);
                        var raw = Encoding.UTF8.GetString(buf, 0, read);
                        var firstLine = raw.Split("\r\n")[0];

                        if (firstLine.Contains("/slow-sync", StringComparison.Ordinal))
                        {
                            syncRequestArrived.TrySetResult();
                            await releaseSyncResponse.Task.WaitAsync(TimeSpan.FromSeconds(5), serverCts.Token);
                            const string payload = "sync-ok";
                            var response = $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n{payload}";
                            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), serverCts.Token);
                        }
                        else if (firstLine.Contains("/slow-async", StringComparison.Ordinal))
                        {
                            asyncRequestArrived.TrySetResult();
                            try
                            {
                                var drain = new byte[64];
                                while (await stream.ReadAsync(drain, serverCts.Token) > 0) { }
                            }
                            catch { }
                            asyncClientDisconnected.TrySetResult();
                        }
                    }
                }, serverCts.Token);
            }
        }, serverCts.Token);

        try
        {
            var prevLoopback = PluginHostHttpOperations.AllowLoopbackForTests;
            PluginHostHttpOperations.AllowLoopbackForTests = true;
            try
            {
                Directory.CreateDirectory(ZenithPaths.PluginsDir);
                var jsPath = Path.Combine(ZenithPaths.PluginsDir, "http-lock-cancel.js");
            await File.WriteAllTextAsync(jsPath, $$"""
                export const manifest = {
                    id: "http-lock-cancel",
                    name: "HTTP Lock & Cancel Test",
                    version: "1.0.0",
                    permissions: ["network"]
                };

                export function register(api) {
                    api.onBeforeGameLaunch(() => {
                        const res = api.http.get("http://127.0.0.1:{{port}}/slow-sync");
                        api.config.set("syncRes", res);
                    });

                    api.onGameLog(() => {
                        api.config.set("logDuringSync", true);
                    });

                    api.http.request({
                        url: "http://127.0.0.1:{{port}}/slow-async",
                        method: "GET",
                        timeoutMs: 15000
                    });
                }
                """, TestContext.Current.CancellationToken);

            using var manager = new PluginManager();
            manager.TrustConfirmationHandler = _ => Task.FromResult(true);
            var host = CreateTestHost(instances, accounts);
            manager.Initialize(host);

            var entry = Assert.Single(manager.Plugins);
            Assert.True(await manager.SetPluginEnabledAsync(entry.Id, true));
            await asyncRequestArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // Start synchronous http.get on a background thread and verify EngineLock is released during I/O
            var launchTask = Task.Run(() => manager.InvokeBeforeGameLaunchAsync(inst!), TestContext.Current.CancellationToken);
            await syncRequestArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // While sync http.get is blocked on network I/O, onGameLog must acquire EngineLock immediately without waiting
            manager.InvokeGameLog(new ZenithLauncher.PluginApi.PluginLogEntry(inst!.Id, "s1", DateTimeOffset.UtcNow, "game", "ping"));
            var logDeadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < logDeadline)
            {
                if (host.LoadPluginConfig("http-lock-cancel").ContainsKey("logDuringSync"))
                    break;
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }
            Assert.True(host.LoadPluginConfig("http-lock-cancel").TryGetValue("logDuringSync", out var logVal) && logVal.GetBoolean());

            releaseSyncResponse.TrySetResult();
            await launchTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            var cfg = host.LoadPluginConfig("http-lock-cancel");
            Assert.Equal("sync-ok", cfg["syncRes"].GetString());
            Assert.True(cfg["logDuringSync"].GetBoolean());

            // Unloading the plugin must cancel the in-flight async HTTP request via LifetimeToken
            Assert.True(await manager.SetPluginEnabledAsync(entry.Id, false));
                await asyncClientDisconnected.Task.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
            }
            finally
            {
                PluginHostHttpOperations.AllowLoopbackForTests = prevLoopback;
            }
        }
        finally
        {
            releaseSyncResponse.TrySetResult();
            serverCts.Cancel();
            listener.Stop();
            try { await serverTask; } catch { }
        }
    }
}
