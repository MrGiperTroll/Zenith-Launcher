using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Settings;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public sealed class ThemeAndClipboardRegressionTests
{
    private sealed class ManualClock : TimeProvider
    {
        public readonly List<ManualTimer> Timers = new();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(() => callback(state));
            Timers.Add(timer);
            return timer;
        }
    }

    // An OS timer callback can already be queued when disposed.
    private sealed class ManualTimer(Action callback) : ITimer
    {
        public bool Disposed { get; private set; }
        public void FireQueued() => callback();
        public bool Change(TimeSpan dueTime, TimeSpan period) => !Disposed;
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }

    [Fact]
    public void ReplacedFlushedAndCancelledRequestsIgnoreQueuedCallbacks()
    {
        var clock = new ManualClock();
        var settings = new ThemePreferences(clock);
        var writes = new List<int>();
        settings.ScheduleSave(() => writes.Add(1));
        settings.ScheduleSave(() => writes.Add(2));
        Assert.True(clock.Timers[0].Disposed);
        clock.Timers[0].FireQueued();
        settings.FlushPending();
        settings.FlushPending();
        clock.Timers[1].FireQueued();
        settings.ScheduleSave(() => writes.Add(3));
        settings.CancelSave();
        clock.Timers[2].FireQueued();
        settings.ScheduleSave(() => writes.Add(4));
        clock.Timers[3].FireQueued();
        clock.Timers[3].FireQueued();
        Assert.Equal(new[] { 2, 4 }, writes);
        Assert.All(clock.Timers, timer => Assert.True(timer.Disposed));
    }

    [AvaloniaFact]
    public async Task CopyActiveUsernameUsesInjectedClipboardWithoutDesktopWindow()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        string? copied = null;
        using var shell = new MainWindowViewModel(new FakeLaunchService(), instances,
            new FakeAccountService(), initializeDiscordRpc: false,
            copyText: text => { copied = text; return Task.FromResult(true); });
        await shell.CopyActiveUsernameAsync();
        Assert.Equal("TestPlayer", copied);
    }
}
