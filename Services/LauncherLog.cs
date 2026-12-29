using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// Non-blocking, size-bounded file logger. Writes asynchronously in batches to .zenith/launcher.log
/// with automatic rotation (max 512 KB active + .old) so UI threads never block on disk I/O.
/// </summary>
public static class LauncherLog
{
    private const long MaxLogBytes = 512 * 1024;
    private const int MaxFlushBatches = 256;
    private const int QueueLimit = 2048;
    private static readonly AutoResetEvent Signal = new(false);
    private static readonly object FileGate = new();
    private static int _workerStarted;
    private static LogBuffer? _active;

    // Data root is pinned in the normal launcher process. Tests and explicit root overrides
    // can change it: retire the entire previous buffer rather than leak records across roots
    // or let an inaccessible former path prevent all future logging.
    private sealed class LogBuffer(string root)
    {
        internal readonly string Root = root;
        internal readonly ConcurrentQueue<string> Pending = new();
        internal int Queued;
        internal long Dropped;
        internal string? Retry;
    }

    private static LogBuffer CurrentBuffer()
    {
        var root = ZenithPaths.AppDataDir;
        while (true)
        {
            var previous = Volatile.Read(ref _active);
            if (previous != null && string.Equals(previous.Root, root, StringComparison.OrdinalIgnoreCase))
                return previous;
            var next = new LogBuffer(root);
            if (ReferenceEquals(Interlocked.CompareExchange(ref _active, next, previous), previous))
                return next;
        }
    }

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warn(string message) => Write("WARN", message, null);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
          .Append("] ").Append(level).Append("  ").Append(message);
        if (ex != null)
        {
            sb.Append("  ->  ").Append(ex.GetType().Name).Append(": ").Append(ex.Message);
            sb.Append('\n').Append(ex.StackTrace);
        }
        sb.Append('\n');

        var state = CurrentBuffer();
        if (Interlocked.Increment(ref state.Queued) > QueueLimit)
        {
            Interlocked.Decrement(ref state.Queued);
            Interlocked.Increment(ref state.Dropped);
            return;
        }
        state.Pending.Enqueue(sb.Length <= 8192 ? sb.ToString() : sb.ToString(0, 8190) + "…\n");
        EnsureWorker();
        Signal.Set();
    }

    public static void Flush()
    {
        for (int i = 0; i < MaxFlushBatches; i++)
        {
            if (!DrainBatch())
                break;
        }
    }

    private static void EnsureWorker()
    {
        if (Interlocked.Exchange(ref _workerStarted, 1) != 0)
            return;

        AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
        Task.Factory.StartNew(WorkerLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private static void WorkerLoop()
    {
        while (true)
        {
            Signal.WaitOne(1000);
            DrainBatch();
        }
    }

    private static bool DrainBatch()
    {
        try
        {
            lock (FileGate)
            {
                var state = CurrentBuffer();
                var path = Path.Combine(state.Root, "launcher.log");
                if (state.Retry != null)
                {
                    Directory.CreateDirectory(state.Root);
                    File.AppendAllText(path, state.Retry);
                    state.Retry = null;

                }
                if (state.Pending.IsEmpty && Interlocked.Read(ref state.Dropped) == 0) return false;


                var batch = new StringBuilder();
                while (state.Pending.TryDequeue(out var entry))
                {
                    Interlocked.Decrement(ref state.Queued);
                    batch.Append(entry);
                    if (batch.Length >= 65536) break;
                }
                if (state.Pending.IsEmpty)
                {
                    var dropped = Interlocked.Exchange(ref state.Dropped, 0);
                    if (dropped > 0) batch.Append("[WARN] Dropped ").Append(dropped).Append(" launcher log entries during overflow.").AppendLine();
                }
                if (batch.Length == 0) return false;

                RotateIfNeeded(path);
                state.Retry = batch.ToString();
                Directory.CreateDirectory(state.Root);
                File.AppendAllText(path, state.Retry);
                state.Retry = null;
            }
        }
        catch
        {
            return false; // Next worker tick retries before draining more entries.
        }

        var active = CurrentBuffer();
        if (!active.Pending.IsEmpty || Interlocked.Read(ref active.Dropped) > 0)
            Signal.Set();

        return true;
    }

    private static void RotateIfNeeded(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && info.Length >= MaxLogBytes)
            {
                var oldPath = path + ".old";
                File.Move(path, oldPath, overwrite: true);
            }
        }
        catch { }
    }
}