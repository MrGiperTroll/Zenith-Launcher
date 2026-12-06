using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Timers;

namespace ZenithLauncher.Services.Launch;

/// <summary>
/// Thread-safe buffered per-instance log writer. Keeps child process stdout/stderr
/// reader threads non-blocking by batching disk appends on a background timer.
/// </summary>
internal static class LaunchLogWriter
{
    private static readonly object LogWriteGate = new();
    private static readonly ConcurrentDictionary<string, ConcurrentQueue<string>> LogQueues = new();
    private static readonly Timer LogFlushTimer = InitLogFlushTimer();

    private static Timer InitLogFlushTimer()
    {
        var timer = new Timer(200) { AutoReset = true, Enabled = true };
        timer.Elapsed += (_, _) => FlushAll();
        return timer;
    }

    public static void FlushAll()
    {
        foreach (var kvp in LogQueues)
        {
            if (kvp.Value.IsEmpty) continue;
            var lines = new List<string>();
            while (kvp.Value.TryDequeue(out var line)) lines.Add(line);
            if (lines.Count == 0) continue;
            lock (LogWriteGate)
            {
                try { File.AppendAllText(kvp.Key, string.Concat(lines)); }
                catch { /* transient file lock is non-fatal */ }
            }
        }
    }

    public static void FlushQueue(string path)
    {
        if (LogQueues.TryRemove(path, out var queue))
        {
            var lines = new List<string>();
            while (queue.TryDequeue(out var line)) lines.Add(line);
            if (lines.Count == 0) return;
            lock (LogWriteGate)
            {
                try { File.AppendAllText(path, string.Concat(lines)); }
                catch { /* transient file lock is non-fatal */ }
            }
        }
    }

    public static void SafeAppend(string path, string text)
    {
        var queue = LogQueues.GetOrAdd(path, _ => new ConcurrentQueue<string>());
        queue.Enqueue(text);
        // Bound flood bursts: drop oldest beyond cap instead of growing forever.
        while (queue.Count > 5000 && queue.TryDequeue(out _)) { }
    }

    public static void SafeWrite(string path, string text)
    {
        lock (LogWriteGate)
        {
            try { File.WriteAllText(path, text); }
            catch { }
        }
    }
}
