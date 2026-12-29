using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.Tests;

public class ManagerRetirementTests
{
    [AvaloniaFact]
    public async Task ReloadWaitsForEnteredOperationAndReentrantLifetimeCallback()
    {
        using var data = new TempAppDataScope();
        using var instances = new InstanceService();
        var bridge = new PluginHostBridge(instances, new FakeAccountService(), getMainWindow: () => null);
        var entered = Signal();
        var cancelled = Signal();
        var reloaded = Signal();
        using var finishCancellation = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int loads = 0, disposed = 0, calls = 0;
        bool disposedAtReload = false;
        var token = TestContext.Current.CancellationToken;
        PluginManager manager = null!;
        var runtime = new FakeManagedUiRuntime("retirement")
        {
            OnLoad = host =>
            {
                if (++loads == 2)
                {
                    disposedAtReload = Volatile.Read(ref disposed) == 1;
                    reloaded.TrySetResult();
                    return;
                }
                host.LifetimeToken.Register(() =>
                {
                    manager.IsPermissionGranted("retirement", "read");
                    cancelled.TrySetResult();
                    finishCancellation.Wait(TimeSpan.FromSeconds(10), token);
                });
                host.GetRequiredService<IPluginOperationHooks>().Before(PluginOperationKind.ProfileCreate, _ =>
                {
                    Interlocked.Increment(ref calls);
                    entered.TrySetResult();
                    release.Wait(TimeSpan.FromSeconds(10), token);
                });
            },
            OnDisposeInstance = () => Interlocked.Increment(ref disposed)
        };
        using var owner = manager = new PluginManager([runtime]);
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        manager.Initialize(bridge);
        var file = Path.Combine(data.Dir, "retirement.dll");
        await File.WriteAllTextAsync(file, "fixture", token);
        Assert.True(await manager.InstallFromFileAsync(file));
        var operations = bridge.ServiceRegistry.Operations;
        var active = Task.Run(() => operations.Begin(PluginOperationKind.ProfileCreate), token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            manager.ReloadPlugins();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            operations.Begin(PluginOperationKind.ProfileCreate);
            Assert.Equal(1, Volatile.Read(ref calls));
            Assert.Equal(0, Volatile.Read(ref disposed));
            Assert.Equal(1, loads);
        }
        finally { release.Set(); finishCancellation.Set(); }
        await active;
        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.True(disposedAtReload);
    }

    [AvaloniaFact]
    public async Task SelfDisableCancelsExchangeWaitButNotTheActualCallbackLease()
    {
        using var data = new TempAppDataScope();
        using var instances = new InstanceService();
        var bridge = new PluginHostBridge(instances, new FakeAccountService(), getMainWindow: () => null);
        var release = Signal();
        var disabled = Signal();
        var disposed = Signal();
        var token = TestContext.Current.CancellationToken;
        PluginManager manager = null!;
        var runtime = new FakeManagedUiRuntime("self-disable")
        {
            OnLoad = host => host.GetRequiredService<IPluginEventBus>().Export("close", async (_, _) =>
            {
                if (await manager.SetPluginEnabledAsync("self-disable", false)) disabled.TrySetResult();
                await release.Task;
                return default;
            }),
            OnDisposeInstance = () => disposed.TrySetResult()
        };
        using var owner = manager = new PluginManager([runtime]);
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        manager.Initialize(bridge);
        var file = Path.Combine(data.Dir, "self-disable.dll");
        await File.WriteAllTextAsync(file, "fixture", token);
        Assert.True(await manager.InstallFromFileAsync(file));
        using var peer = new PluginLifecycleScope("sender");
        IPluginEventBus bus = new PluginExchange.Endpoint(bridge.ServiceRegistry.Exchange, peer);
        try
        {
            var waiting = bus.RequestAsync("close", ct: token);
            await disabled.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.False(disposed.Task.IsCompleted);
            await Assert.ThrowsAsync<KeyNotFoundException>(() => bus.RequestAsync("close", ct: token));
        }
        finally { release.TrySetResult(); }
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
