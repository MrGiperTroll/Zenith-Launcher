using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Managed FileSystemWatcher lifecycle, debounced auto-refresh, error recovery,
/// and self-operation suppression for <see cref="FileListViewModel"/>.
/// </summary>
public partial class FileListViewModel
{
    private const int WatcherDebounceMs = 350;
    private const int SuppressTailMs = 800;

    private readonly object _watcherGate = new();
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _watcherDebounceCts;
    private bool _watcherActive;
    private int _suppressWatcherCount;
    private long _suppressWatcherUntilTicks;
    private volatile bool _disposed;

    /// <summary>
    /// Enables or disables file-system watching for this folder.
    /// When enabled and the target folder does not exist yet, this is a safe no-op
    /// until called again after the folder is created.
    /// </summary>
    public void SetWatcherActive(bool active)
    {
        lock (_watcherGate)
        {
            if (_disposed)
                return;

            _watcherActive = active;
            if (active)
            {
                if (_watcher == null && Directory.Exists(_folder))
                    StartWatcherLocked();
            }
            else
            {
                CancelWatcherDebounceLocked();
                DisposeWatcherSafe(ref _watcher);
            }
        }
    }

    private void StartWatcherLocked()
    {
        DisposeWatcherSafe(ref _watcher);
        if (_disposed || !_watcherActive || string.IsNullOrWhiteSpace(_folder) || !Directory.Exists(_folder))
            return;

        try
        {
            var watcher = new FileSystemWatcher(_folder)
            {
                NotifyFilter = NotifyFilters.FileName
                             | NotifyFilters.DirectoryName
                             | NotifyFilters.LastWrite
                             | NotifyFilters.Size
            };
            watcher.Created += OnFolderFsChanged;
            watcher.Deleted += OnFolderFsChanged;
            watcher.Changed += OnFolderFsChanged;
            watcher.Renamed += OnFolderFsRenamed;
            watcher.Error += OnFolderWatcherError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"FileListViewModel watcher disabled for '{_folder}': {ex.Message}");
        }
    }

    private static void DisposeWatcherSafe(ref FileSystemWatcher? watcher)
    {
        var current = watcher;
        watcher = null;
        if (current == null)
            return;

        try
        {
            current.EnableRaisingEvents = false;
            current.Dispose();
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"FileListViewModel watcher dispose warning: {ex.Message}");
        }
    }

    private void CancelWatcherDebounceLocked()
    {
        var cts = _watcherDebounceCts;
        _watcherDebounceCts = null;
        if (cts == null)
            return;

        try
        {
            cts.Cancel();
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed during shutdown race.
        }
    }

    internal void BeginSuppressWatcher()
    {
        Interlocked.Increment(ref _suppressWatcherCount);
        Interlocked.Exchange(ref _suppressWatcherUntilTicks, Environment.TickCount64 + SuppressTailMs);
    }

    internal void EndSuppressWatcher()
    {
        Interlocked.Exchange(ref _suppressWatcherUntilTicks, Environment.TickCount64 + SuppressTailMs);
        var remaining = Interlocked.Decrement(ref _suppressWatcherCount);
        if (remaining < 0)
            Interlocked.Exchange(ref _suppressWatcherCount, 0);
    }

    private bool IsWatcherSuppressed() =>
        _disposed ||
        Volatile.Read(ref _suppressWatcherCount) > 0 ||
        Environment.TickCount64 < Volatile.Read(ref _suppressWatcherUntilTicks);

    private void OnFolderFsChanged(object sender, FileSystemEventArgs e)
    {
        if (IsWatcherSuppressed())
            return;
        ScheduleWatcherRefresh();
    }

    private void OnFolderFsRenamed(object sender, RenamedEventArgs e)
    {
        if (IsWatcherSuppressed())
            return;
        ScheduleWatcherRefresh();
    }

    private void OnFolderWatcherError(object sender, ErrorEventArgs e)
    {
        if (_disposed)
            return;

        LauncherLog.Warn($"FileListViewModel watcher error for '{_folder}': {e.GetException().Message}");
        lock (_watcherGate)
        {
            if (_watcherActive && !_disposed)
                StartWatcherLocked();
        }
        ScheduleWatcherRefresh();
    }

    private void ScheduleWatcherRefresh()
    {
        if (_disposed)
            return;

        CancellationToken token;
        lock (_watcherGate)
        {
            if (_disposed || !_watcherActive)
                return;

            CancelWatcherDebounceLocked();
            _watcherDebounceCts = new CancellationTokenSource();
            token = _watcherDebounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(WatcherDebounceMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || IsWatcherSuppressed() || _disposed)
                    return;

                if (Application.Current != null)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed)
                            _ = RefreshAsync();
                    });
                }
                else
                {
                    await RefreshAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Debounce superseded by a newer file event or deactivation.
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"FileListViewModel watcher refresh failed for '{_folder}': {ex.Message}");
            }
        }, token);
    }

    private void DisposeWatcher()
    {
        _disposed = true;
        lock (_watcherGate)
        {
            _watcherActive = false;
            CancelWatcherDebounceLocked();
            DisposeWatcherSafe(ref _watcher);
        }
    }
}
