using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace ZenithLauncher.Services.Launch;

/// <summary>Readers only hold the queue gate. One consumer owns all disk operations and retries.</summary>
internal static class LaunchLogWriter
{
    private sealed class Pending
    {
        internal readonly Queue<string> Lines = new();
        internal string? Header;
        internal string? Retry;
        internal int Dropped;
        internal bool Reported;
    }

    private const int Capacity = 5000;
    private static readonly object QueueGate = new();
    private static readonly object WriteGate = new();
    private static readonly Dictionary<string, Pending> Queues = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Timer FlushTimer = new(_ => FlushAll(), null, 200, 200);

    public static void FlushAll()
    {
        if (!Monitor.TryEnter(WriteGate)) return;
        try
        {
            string[] paths;
            lock (QueueGate) paths = [.. Queues.Keys];
            foreach (var path in paths) FlushLocked(path);
        }
        finally { Monitor.Exit(WriteGate); }
    }

    public static void FlushQueue(string path)
    {
        lock (WriteGate) FlushLocked(path);
    }

    private static void FlushLocked(string path)
    {
        Pending pending;
        lock (QueueGate)
        {
            if (!Queues.TryGetValue(path, out var queue)) return;
            pending = queue;
        }
        try
        {
            if (pending.Header != null)
            {
                File.WriteAllText(path, pending.Header);
                pending.Header = null;
            }
            // A failed batch stays ahead of later arrivals and outside the flood cap.
            if (pending.Retry != null)
            {
                File.AppendAllText(path, pending.Retry);
                pending.Retry = null;
            }
            string[] batch;
            int dropped;
            lock (QueueGate)
            {
                batch = pending.Lines.ToArray();
                pending.Lines.Clear();
                dropped = pending.Dropped;
                pending.Dropped = 0;
            }
            if (batch.Length > 0)
            {
                var prefix = dropped == 0 ? "" : $"[WARN] Dropped {dropped} log lines during overflow.\n";
                pending.Retry = prefix + string.Concat(batch);
                File.AppendAllText(path, pending.Retry);
                pending.Retry = null;
            }
            pending.Reported = false;
            lock (QueueGate)
            {
                // No producer can still hold this queue after removal.
                if (pending.Lines.Count == 0) Queues.Remove(path);
            }
        }
        catch (Exception ex)
        {
            if (!pending.Reported) LauncherLog.Warn($"Retrying game log write '{path}': {ex.Message}");
            pending.Reported = true;
        }
    }

    public static void SafeAppend(string path, string text)
    {
        lock (QueueGate)
        {
            if (!Queues.TryGetValue(path, out var queue)) Queues[path] = queue = new();
            if (queue.Lines.Count >= Capacity)
            {
                queue.Lines.Dequeue();
                queue.Dropped++;
            }
            queue.Lines.Enqueue(text);
        }
    }

    public static void SafeWrite(string path, string text)
    {
        lock (WriteGate)
        {
            FlushLocked(path);
            lock (QueueGate)
            {
                // If the preceding session is still locked, append a boundary instead of losing its tail.
                if (Queues.ContainsKey(path)) SafeAppend(path, text);
                else Queues[path] = new Pending { Header = text };
            }
            FlushLocked(path);
        }
    }
}
