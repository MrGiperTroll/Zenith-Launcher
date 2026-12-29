using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.Tests;

public class ManagedPluginDrainTests
{
    private sealed class WaitingPlugin : IZenithPlugin
    {
        public readonly TaskCompletionSource Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;
        public void Initialize(IPluginHost host) { }
        public async Task OnBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            using var registration = ct.Register(() => Cancelled.TrySetResult());
            await Released.Task.ConfigureAwait(false);
        }
        public void Dispose() => Disposed.TrySetResult();
    }

    [Fact]
    public async Task DisableCancelsAndRejectsNewCallsButWaitsForEnteredCallbackBeforeUnload()
    {
        var plugin = new WaitingPlugin();
        var context = new BeforeLaunchContext { Instance = new PluginInstanceInfo() };
        var alc = new DotNetPluginRuntime.PluginAssemblyLoadContext(typeof(ManagedPluginDrainTests).Assembly.Location, new Dictionary<string, string>());
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        alc.Unloading += _ => unloaded.TrySetResult();
        using var instance = new DotNetPluginRuntime.DotNetPluginInstance(alc, plugin, new PluginManifest(), [], (_, ex) => throw ex);
        var running = instance.InvokeBeforeGameLaunchAsync(context, TestContext.Current.CancellationToken);
        try
        {
            instance.Dispose();
            await plugin.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(plugin.Disposed.Task.IsCompleted);
            Assert.False(unloaded.Task.IsCompleted);
            await instance.InvokeBeforeGameLaunchAsync(context, TestContext.Current.CancellationToken);
            Assert.Equal(1, plugin.Calls);
        }
        finally { plugin.Released.TrySetResult(); }
        await running;
        await unloaded.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(plugin.Disposed.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ScopeRetirementCancelsManagedHookAndRejectsStaleSnapshotDuringExchangeDrain()
    {
        using var scope = new PluginLifecycleScope("retiring");
        var plugin = new WaitingPlugin();
        var context = new BeforeLaunchContext { Instance = new PluginInstanceInfo() };
        var alc = new DotNetPluginRuntime.PluginAssemblyLoadContext(typeof(ManagedPluginDrainTests).Assembly.Location, new Dictionary<string, string>());
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        alc.Unloading += _ => unloaded.TrySetResult();
        using var instance = new DotNetPluginRuntime.DotNetPluginInstance(alc, plugin, new PluginManifest(), [], (_, ex) => throw ex, scope);
        var token = TestContext.Current.CancellationToken;
        using var exchange = scope.TryEnter()!;
        var running = instance.InvokeBeforeGameLaunchAsync(context, token);
        var drained = scope.CloseAdmission();
        try
        {
            await scope.CancelLifetimeAsync().WaitAsync(TimeSpan.FromSeconds(5), token);
            await plugin.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await instance.InvokeBeforeGameLaunchAsync(context, token);
            Assert.Equal(1, plugin.Calls);
            Assert.False(drained.IsCompleted);
            Assert.False(plugin.Disposed.Task.IsCompleted);
        }
        finally { plugin.Released.TrySetResult(); }
        await running;
        Assert.False(drained.IsCompleted);
        exchange.Dispose();
        await drained.WaitAsync(TimeSpan.FromSeconds(5), token);
        scope.Dispose();
        instance.Dispose();
        await unloaded.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.True(plugin.Disposed.Task.IsCompletedSuccessfully);
    }
}
