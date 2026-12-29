using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.ViewModels;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class PluginLaunchTests
{
    [AvaloniaFact]
    public async Task ProcessStreamsHaveSessionIdsAndTailBeforeExit()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var service = new LaunchService(instances);
        var logs = new ConcurrentQueue<PluginLogEntry>();
        var done = new ConcurrentDictionary<string, (string Session, string[] Tail)>();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.GameLog += logs.Enqueue;
        service.SessionEnded += (model, session, _, tail, _) =>
        {
            done[model.Id] = (session, tail);
            if (done.Count == 2) finished.TrySetResult();
        };
        var ct = TestContext.Current.CancellationToken;
        foreach (var name in new[] { "one", "two" })
        {
            var instance = (await instances.CreateInstanceAsync(name, "1.21.4"))!;
            var cmd = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /c \"echo {name}& echo {name}-fatal 1>&2\"") { CreateNoWindow = true };
            service.StartMonitoredGameProcess(instance, new AccountModel(), new Process { StartInfo = cmd }, Path.Combine(scope.Dir, name + ".log"), ct);
        }
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(8), ct);
        Assert.Equal(2, done.Values.Select(x => x.Session).Distinct().Count());
        foreach (var profile in instances.GetInstances())
        {
            var exit = done[profile.Id];
            var lines = logs.Where(l => l.LaunchSessionId == exit.Session).ToList();
            Assert.All(lines, l => Assert.Equal(profile.Id, l.InstanceId));
            Assert.Contains(lines, l => l.Stream == "stdout" && l.Message.Trim() == profile.Name);
            Assert.Contains(lines, l => l.Stream == "stderr" && l.Message.Trim() == profile.Name + "-fatal");
            Assert.Contains(exit.Tail, l => l.Contains(profile.Name + "-fatal"));
            Assert.Contains(profile.Name + "-fatal", File.ReadAllText(Path.Combine(scope.Dir, profile.Name + ".log")));
        }
    }

    [AvaloniaFact]
    public async Task ManualStopIsMarkedOnThatSession()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var service = new LaunchService(instances);
        var ct = TestContext.Current.CancellationToken;
        var profile = (await instances.CreateInstanceAsync("Stop", "1.21.4"))!;
        var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.SessionEnded += (_, _, _, _, manual) => stopped.TrySetResult(manual);
        var cmd = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/d /c ping -n 15 127.0.0.1 >nul") { CreateNoWindow = true };
        service.StartMonitoredGameProcess(profile, new AccountModel(), new Process { StartInfo = cmd },
            Path.Combine(scope.Dir, "stop.log"), ct);
        service.KillProcess(profile.Id);
        Assert.True(await stopped.Task.WaitAsync(TimeSpan.FromSeconds(8), ct));
    }

    [Fact]
    public async Task BlockedConsumerCannotBlockReadersOrLoseLifecycleBarriers()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var seen = new ConcurrentQueue<string>();
        using var queue = new PluginLogDelivery(entry =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            seen.Enqueue(entry.Message);
        });
        var ct = TestContext.Current.CancellationToken;
        void Post(int n) => queue.Post(new("session", "profile", DateTimeOffset.UtcNow, "stdout", n.ToString()));
        var producer = Task.Run(() => Post(0), ct);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
            await producer.WaitAsync(TimeSpan.FromSeconds(1), ct);
            for (int i = 1; i <= PluginLogDelivery.Capacity + 11; i++) Post(i);
            Assert.Equal(11, queue.Dropped);
        }
        finally { release.Set(); }
        await queue.Barrier(() => { seen.Enqueue("exit"); return Task.CompletedTask; });
        Assert.Equal("0", seen.First());
        Assert.Equal("12", seen.ElementAt(1));
        Assert.Equal("exit", seen.Last());
        Assert.Equal(PluginLogDelivery.Capacity + 2, seen.Count);
    }

    [AvaloniaFact]
    public void MainViewModelDisposesOwnedManagerExactlyOnce()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);
        Assert.False(vm.PluginsManager.IsDisposed);
        vm.Dispose();
        vm.Dispose();
        Assert.True(vm.PluginsManager.IsDisposed);
        Assert.Empty(vm.PluginsManager.Plugins);
    }

    private static PluginManager Manager(InstanceService instances)
    {
        var manager = new PluginManager([new JsPluginRuntime()]);
        manager.TrustConfirmationHandler = req => { req.Completion.TrySetResult(true); return req.Completion.Task; };
        manager.Initialize(CreateTestHost(instances, new FakeAccountService()), seedBundledPlugins: false);
        return manager;
    }

    [Fact]
    public async Task AsyncBeforeLaunchCommitsOnlyAfterTimerAndSupportsCancellation()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var manager = Manager(instances);
        var js = Path.Combine(scope.Dir, "async-hook.js");
        File.WriteAllText(js, """
            export const manifest = { id: 'async-hook', name: 'Promise probe', version: '1.0.0' };
            export function register(api) {
              api.onBeforeGameLaunch(async ctx => {
                if (ctx.instance.name === 'wait') await new Promise(() => {});
                await new Promise(resolve => api.timers.setTimeout(() => resolve(true), 70));
                ctx.addJvmArg('-Dafter=1'); ctx.addGameArg('--after'); ctx.setEnv('AFTER', 'yes');
              });
              api.onBeforeGameLaunch(ctx => { if (ctx.envVars.AFTER === 'yes') ctx.addGameArg('observed'); });
            }
            """);
        Assert.True(await manager.InstallFromFileAsync(js));
        var result = await manager.InvokeBeforeGameLaunchAsync(new InstanceModel { Name = "ok" }, TestContext.Current.CancellationToken);
        Assert.Contains("-Dafter=1", result.ExtraJvmArgs);
        Assert.Equal("yes", result.EnvVars["AFTER"]);
        Assert.Equal(new[] { "--after", "observed" }, result.ExtraGameArgs);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.InvokeBeforeGameLaunchAsync(new InstanceModel { Name = "wait" }, stop.Token));
    }

    [Fact]
    public async Task UnsettledPromiseTimesOutWithoutPublishingPartialChanges()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var manager = Manager(instances);
        var js = Path.Combine(scope.Dir, "never-settles.js");
        File.WriteAllText(js, """
            export const manifest = { id: 'never-settles', name: 'Timeout probe', version: '1.0.0' };
            export function register(api) {
              api.onBeforeGameLaunch(ctx => { ctx.addGameArg('partial'); return new Promise(() => {}); });
              api.onBeforeGameLaunch(ctx => ctx.addGameArg('next'));
            }
            """);
        Assert.True(await manager.InstallFromFileAsync(js));
        var ct = TestContext.Current.CancellationToken;
        var result = await manager.InvokeBeforeGameLaunchAsync(new InstanceModel(), ct).WaitAsync(TimeSpan.FromSeconds(9), ct);
        Assert.Equal(new[] { "next" }, result.ExtraGameArgs);
    }

    [AvaloniaFact]
    public async Task CrashDoctorSeparatesInterleavedSessionsAndRejectsStaleLines()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var a = (await instances.CreateInstanceAsync("A", "1.21.4"))!;
        var b = (await instances.CreateInstanceAsync("B", "1.21.4"))!;
        using var manager = Manager(instances);
        // Add an observation point to a private copy, after the real bundled plugin's routing checks.
        var source = File.ReadAllText(Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js"));
        var js = Path.Combine(scope.Dir, "crash-doctor.js");
        File.WriteAllText(js, source.Replace("pushSessionLine(session, line);", "pushSessionLine(session, line); api.config.set(session.instanceId, readSessionLines(session).join('|'));"));
        Assert.True(await manager.InstallFromFileAsync(js));
        await manager.InvokeGameLaunchedAsync(a, "session-a");
        await manager.InvokeGameLaunchedAsync(b, "session-b");
        manager.InvokeGameLog(new("session-a", a.Id, DateTimeOffset.UtcNow, "stdout", "first"));
        manager.InvokeGameLog(new("session-b", b.Id, DateTimeOffset.UtcNow, "stderr", "second"));
        manager.InvokeGameLog(new("old-session", a.Id, DateTimeOffset.UtcNow, "stdout", "stale"));
        manager.InvokeGameLog(new("session-a", a.Id, DateTimeOffset.UtcNow, "stderr", "third"));
        manager.InvokeLogReceived("ambiguous");
        await manager.InvokeGameExitedAsync(a, 0, "session-a", []);
        await manager.InvokeGameExitedAsync(b, 0, "session-b", []);
        var cfg = new PluginHostBridge(instances, new FakeAccountService()).LoadPluginConfig("crash-doctor");
        Assert.Equal("first|third", cfg[a.Id].GetString());
        Assert.Equal("second", cfg[b.Id].GetString());
    }

    [AvaloniaFact]
    public async Task CrashDoctorHandlesThousandsOfGameLogsAndLargeLatestLogWithoutMemoryLimitError()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var inst = (await instances.CreateInstanceAsync("StressTest", "1.21.4"))!;
        using var manager = Manager(instances);

        var source = File.ReadAllText(Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js"));
        var js = Path.Combine(scope.Dir, "crash-doctor.js");
        File.WriteAllText(js, source);
        Assert.True(await manager.InstallFromFileAsync(js));

        var logsDir = Path.Combine(inst.Path, "logs");
        Directory.CreateDirectory(logsDir);
        var latestLogPath = Path.Combine(logsDir, "latest.log");
        var fillerLine = "[12:00:00] [Render thread/INFO]: " + new string('A', 200) + Environment.NewLine;
        using (var writer = new StreamWriter(latestLogPath))
        {
            for (var i = 0; i < 25_000; i++)
                writer.Write(fillerLine);
            writer.WriteLine("[12:59:59] [main/ERROR]: java.lang.OutOfMemoryError: Java heap space");
        }

        await manager.InvokeGameLaunchedAsync(inst, "session-stress");

        var longPayload = new string('X', 3500);
        for (var i = 0; i < 5_000; i++)
        {
            var msg = (i % 50 == 0)
                ? $"[12:00:00] [Server thread/INFO]: line-{i} {longPayload}"
                : $"[12:00:00] [Render thread/INFO]: tick log entry #{i}";
            manager.InvokeGameLog(new("session-stress", inst.Id, DateTimeOffset.UtcNow, "stdout", msg));
        }

        await manager.InvokeGameExitedAsync(inst, 1, "session-stress",
            ["[12:59:59] [main/ERROR]: java.lang.OutOfMemoryError: Java heap space"]);

        var plugin = manager.Plugins.Single(p => p.Id == "crash-doctor");
        Assert.True(string.IsNullOrEmpty(plugin.LastError), $"Unexpected plugin runtime error: {plugin.LastError}");
        Assert.True(plugin.IsEnabled);
    }
}
