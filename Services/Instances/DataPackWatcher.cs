using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Instances;

internal sealed class DataPackWatcher(Func<bool> isActive, Action refresh) : IDisposable
{
    private volatile bool _disposed;
    private const int DataPacksWatcherDebounceMs = 350;

    private readonly object _dataPacksWatcherGate = new();
    private FileSystemWatcher? _dataPacksWatcher;
    private CancellationTokenSource? _dataPacksWatcherCts;
    private string? _dataPacksWatchedFolder;

    public void Watch(string root, string? world)
    {
        lock (_dataPacksWatcherGate)
        {
            if (_disposed || string.IsNullOrWhiteSpace(world))
            {
                StopDataPacksWatcherLocked();
                return;
            }

            string folder;
            try
            {
                folder = InstanceWorldContent.PackFolder(root, world);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
            {
                LauncherLog.Warn($"Ignoring invalid world path '{world}' in DataPackWatcher: {ex.Message}");
                StopDataPacksWatcherLocked();
                return;
            }
            if (!Directory.Exists(folder))
            {
                StopDataPacksWatcherLocked();
                return;
            }

            if (_dataPacksWatcher != null &&
                string.Equals(_dataPacksWatchedFolder, folder, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            StartDataPacksWatcherLocked(folder);
        }
    }

    private void StartDataPacksWatcherLocked(string folder)
    {
        StopDataPacksWatcherLocked();
        if (_disposed || !Directory.Exists(folder))
            return;

        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.FileName
                             | NotifyFilters.DirectoryName
                             | NotifyFilters.LastWrite
                             | NotifyFilters.Size
            };
            watcher.Created += OnDataPacksFsChanged;
            watcher.Deleted += OnDataPacksFsChanged;
            watcher.Changed += OnDataPacksFsChanged;
            watcher.Renamed += OnDataPacksFsRenamed;
            watcher.Error += OnDataPacksWatcherError;
            watcher.EnableRaisingEvents = true;
            _dataPacksWatcher = watcher;
            _dataPacksWatchedFolder = folder;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"DataPacks watcher disabled for '{folder}': {ex.Message}");
        }
    }

    private void StopDataPacksWatcherLocked()
    {
        CancelDataPacksDebounceLocked();

        var watcher = _dataPacksWatcher;
        _dataPacksWatcher = null;
        _dataPacksWatchedFolder = null;
        if (watcher == null)
            return;

        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"DataPacks watcher dispose warning: {ex.Message}");
        }
    }

    private void CancelDataPacksDebounceLocked()
    {
        var cts = _dataPacksWatcherCts;
        _dataPacksWatcherCts = null;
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

    private void OnDataPacksFsChanged(object sender, FileSystemEventArgs e)
    {
        if (!_disposed)
            ScheduleDataPacksRefresh();
    }

    private void OnDataPacksFsRenamed(object sender, RenamedEventArgs e)
    {
        if (!_disposed)
            ScheduleDataPacksRefresh();
    }

    private void OnDataPacksWatcherError(object sender, ErrorEventArgs e)
    {
        if (_disposed)
            return;

        LauncherLog.Warn($"DataPacks watcher error: {e.GetException().Message}");
        lock (_dataPacksWatcherGate)
        {
            if (!_disposed && isActive() && !string.IsNullOrWhiteSpace(_dataPacksWatchedFolder))
                StartDataPacksWatcherLocked(_dataPacksWatchedFolder);
        }
        ScheduleDataPacksRefresh();
    }

    private void ScheduleDataPacksRefresh()
    {
        if (_disposed)
            return;

        CancellationToken token;
        lock (_dataPacksWatcherGate)
        {
            if (_disposed || _dataPacksWatcher == null)
                return;

            CancelDataPacksDebounceLocked();
            _dataPacksWatcherCts = new CancellationTokenSource();
            token = _dataPacksWatcherCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(DataPacksWatcherDebounceMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed)
                    return;

                refresh();
            }
            catch (OperationCanceledException)
            {
                // Debounce superseded by newer event or tab switch.
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"DataPacks watcher refresh failed: {ex.Message}");
            }
        }, token);
    }

    public void Dispose()
    {
        lock (_dataPacksWatcherGate)
        {
            _disposed = true;
            StopDataPacksWatcherLocked();
        }
    }
}
