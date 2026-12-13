using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

/// <summary>Single on-demand consumer. Never take a plugin or engine lock on a process reader.</summary>
internal sealed class PluginLogDelivery(Action<PluginLogEntry> deliver) : IDisposable
{
    internal const int Capacity = 2048;
    private sealed record Item(PluginLogEntry? Entry, Func<Task>? Lifecycle, TaskCompletionSource? Done);
    private readonly object _gate = new();
    private readonly LinkedList<Item> _pending = new();
    private readonly Queue<LinkedListNode<Item>> _lines = new();
    private bool _running, _closed;
    private long _dropped;
    internal long Dropped { get { lock (_gate) return _dropped; } }

    internal void Post(PluginLogEntry entry)
    {
        lock (_gate)
        {
            if (_closed) return;
            if (_lines.Count == Capacity)
            {
                _pending.Remove(_lines.Dequeue());
                _dropped++;
            }
            _lines.Enqueue(_pending.AddLast(new Item(entry, null, null)));
            StartLocked();
        }
    }

    // Launch and exit form ordering barriers and are not subject to line eviction.
    internal Task Barrier(Func<Task> callback)
    {
        lock (_gate)
        {
            if (_closed) return Task.CompletedTask;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending.AddLast(new Item(null, callback, done));
            StartLocked();
            return done.Task;
        }
    }

    private void StartLocked()
    {
        if (_running) return;
        _running = true;
        _ = Task.Run(DrainAsync);
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            Item item;
            lock (_gate)
            {
                if (_pending.First == null) { _running = false; return; }
                item = _pending.First.Value;
                _pending.RemoveFirst();
                if (item.Entry != null) _lines.Dequeue();
            }
            try
            {
                if (item.Entry != null) deliver(item.Entry);
                else await item.Lifecycle!().ConfigureAwait(false);
            }
            catch (Exception ex) { LauncherLog.Error("Plugin game event failed", ex); }
            finally { item.Done?.TrySetResult(); }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            foreach (var item in _pending) item.Done?.TrySetResult();
            _pending.Clear();
            _lines.Clear();
        }
    }
}
