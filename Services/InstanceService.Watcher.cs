using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// FileSystemWatcher lifecycle, debounced auto-reload, external mutation suppression,
/// and lightweight disk snapshot reconciliation for <see cref="InstanceService"/>.
/// </summary>
public partial class InstanceService
{
    private const int WatcherDebounceMs = 400;
    private const int SuppressTailMs = 1000;

    private readonly object _watcherGate = new();
    private CancellationTokenSource? _watcherDebounceCts;
    private int _suppressWatcherCount;
    private int _externalMutationDepth;
    private long _suppressWatcherUntilTicks;
    private FileSystemWatcher? _watcher;
    private FileSystemWatcher? _storeWatcher;
    private volatile bool _disposed;

    private DateTime _lastKnownStoreWriteUtc;
    private long _lastKnownStoreLength = -1;
    private string[] _lastKnownDirNames = Array.Empty<string>();

    private sealed class ExternalMutationScope : IDisposable
    {
        private readonly InstanceService _owner;
        private int _disposedFlag;

        public ExternalMutationScope(InstanceService owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposedFlag, 1) == 0)
                _owner.EndExternalMutationScope();
        }
    }

    public IDisposable BeginExternalMutationScope()
    {
        BeginSuppressWatcher();
        if (Interlocked.Increment(ref _externalMutationDepth) == 1)
        {
            lock (_watcherGate)
                DisposeWatcherSafe(ref _watcher);
        }
        return new ExternalMutationScope(this);
    }

    private void EndExternalMutationScope()
    {
        try
        {
            if (Interlocked.Decrement(ref _externalMutationDepth) <= 0)
            {
                Interlocked.Exchange(ref _externalMutationDepth, 0);
                if (!_disposed)
                {
                    lock (_watcherGate)
                    {
                        if (_watcher == null && !_disposed)
                            StartInstancesDirWatcherLocked();
                    }
                }
            }
        }
        finally
        {
            EndSuppressWatcher();
        }
    }

    private void StartWatchers()
    {
        if (_disposed)
            return;

        lock (_watcherGate)
        {
            StartInstancesDirWatcherLocked();
            StartStoreFileWatcherLocked();
        }
    }

    private void StartInstancesDirWatcherLocked()
    {
        DisposeWatcherSafe(ref _watcher);
        if (_disposed || !Directory.Exists(_instancesDir))
            return;

        try
        {
            var watcher = new FileSystemWatcher(_instancesDir)
            {
                NotifyFilter = NotifyFilters.DirectoryName
            };
            watcher.Created += OnWatcherCreated;
            watcher.Deleted += OnWatcherDeleted;
            watcher.Renamed += OnWatcherRenamed;
            watcher.Error += OnInstancesWatcherError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"InstanceService FileSystemWatcher disabled: {ex.Message}");
        }
    }

    private void StartStoreFileWatcherLocked()
    {
        DisposeWatcherSafe(ref _storeWatcher);
        var storeDir = Path.GetDirectoryName(_instancesFilePath);
        var storeName = Path.GetFileName(_instancesFilePath);
        if (_disposed || string.IsNullOrWhiteSpace(storeDir) || string.IsNullOrWhiteSpace(storeName) || !Directory.Exists(storeDir))
            return;

        try
        {
            var watcher = new FileSystemWatcher(storeDir, storeName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            watcher.Changed += OnStoreWatcherChanged;
            watcher.Created += OnStoreWatcherChanged;
            watcher.Renamed += OnStoreWatcherChanged;
            watcher.Error += OnStoreWatcherError;
            watcher.EnableRaisingEvents = true;
            _storeWatcher = watcher;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"InstanceService store FileSystemWatcher disabled: {ex.Message}");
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
            LauncherLog.Warn($"InstanceService watcher dispose warning: {ex.Message}");
        }
    }

    private void BeginSuppressWatcher()
    {
        Interlocked.Increment(ref _suppressWatcherCount);
        Interlocked.Exchange(ref _suppressWatcherUntilTicks, Environment.TickCount64 + SuppressTailMs);
    }

    private void EndSuppressWatcher()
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

    private bool IsUnderInstancesDir(string? path) =>
        WindowsPathSafety.IsUnderDirectory(path, _instancesDir);

    private static bool TryDirectoryEquals(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;
        if (WindowsPathSafety.HasAlternateDataStream(a) || WindowsPathSafety.HasAlternateDataStream(b))
            return false;
        try
        {
            return string.Equals(DirectoryKey(a), DirectoryKey(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private void OnWatcherCreated(object sender, FileSystemEventArgs e)
    {
        if (IsWatcherSuppressed()) return;
        ScheduleWatcherReload();
    }

    private void OnWatcherDeleted(object sender, FileSystemEventArgs e)
    {
        if (IsWatcherSuppressed()) return;
        ScheduleWatcherReload(pruneDeletedUnderInstancesDir: true);
    }

    private void OnStoreWatcherChanged(object sender, FileSystemEventArgs e)
    {
        if (IsWatcherSuppressed()) return;
        ScheduleWatcherReload(pruneDeletedUnderInstancesDir: true);
    }

    private void OnInstancesWatcherError(object sender, ErrorEventArgs e)
    {
        if (_disposed) return;
        LauncherLog.Warn($"InstanceService directory watcher error: {e.GetException().Message}");
        lock (_watcherGate)
        {
            if (Volatile.Read(ref _externalMutationDepth) == 0)
                StartInstancesDirWatcherLocked();
        }
        ScheduleWatcherReload(pruneDeletedUnderInstancesDir: true);
    }

    private void OnStoreWatcherError(object sender, ErrorEventArgs e)
    {
        if (_disposed) return;
        LauncherLog.Warn($"InstanceService store watcher error: {e.GetException().Message}");
        lock (_watcherGate)
        {
            StartStoreFileWatcherLocked();
        }
        ScheduleWatcherReload(pruneDeletedUnderInstancesDir: true);
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (IsWatcherSuppressed()) return;

        var newLeaf = Path.GetFileName(e.FullPath);
        if (!string.IsNullOrEmpty(newLeaf) && IsLauncherReservedSubdir(newLeaf))
            return;

        Models.InstanceModel? renamed;
        string oldPath = string.Empty;
        string oldName = string.Empty;
        lock (_lock)
        {
            renamed = _instances.FirstOrDefault(i => TryDirectoryEquals(i.Path, e.OldFullPath));

            if (renamed != null)
            {
                if (IsBusy(renamed) || !WindowsPathSafety.IsDirectChildOf(e.FullPath, _instancesDir))
                    return;

                oldPath = renamed.Path;
                oldName = renamed.Name;
                renamed.Path = e.FullPath;
                if (!string.IsNullOrWhiteSpace(e.Name) &&
                    string.Equals(oldName, Path.GetFileName(e.OldFullPath), StringComparison.OrdinalIgnoreCase))
                {
                    renamed.Name = e.Name;
                }
            }
        }

        if (renamed != null)
        {
            bool changed = false;
            try
            {
                SaveInstance(renamed);
                try { Catalog.ContentInstalledRegistry.MigrateLegacy(oldPath, e.FullPath); }
                catch (Exception ex) { LauncherLog.Error("Failed to migrate legacy content registry", ex); }
                changed = true;
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    if (TryDirectoryEquals(renamed.Path, e.FullPath))
                    {
                        renamed.Path = oldPath;
                        renamed.Name = oldName;
                    }
                }
                LauncherLog.Error("Failed to persist external profile rename", ex);
            }

            if (changed)
                InstancesChanged?.Invoke();
            return;
        }

        ScheduleWatcherReload(pruneDeletedUnderInstancesDir: true);
    }

    private void ScheduleWatcherReload(bool pruneDeletedUnderInstancesDir = false)
    {
        if (_disposed)
            return;

        CancellationToken token;
        lock (_watcherGate)
        {
            if (_disposed)
                return;

            _watcherDebounceCts?.Cancel();
            _watcherDebounceCts?.Dispose();
            _watcherDebounceCts = new CancellationTokenSource();
            token = _watcherDebounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(WatcherDebounceMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || IsWatcherSuppressed())
                    return;

                LoadInstances();
                if (pruneDeletedUnderInstancesDir)
                    PruneDeletedInstancesDirEntries();
                if (!_disposed)
                    InstancesChanged?.Invoke();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                LauncherLog.Warn($"InstanceService watcher reload error: {ex.Message}");
            }
        }, token);
    }

    private void PruneDeletedInstancesDirEntries()
    {
        lock (_lock)
        {
            if (_indexReadFailed || !Directory.Exists(_instancesDir))
                return;

            int removed = _instances.RemoveAll(i => !IsBusy(i) && IsUnderInstancesDir(i.Path) && !Directory.Exists(i.Path));
            if (removed > 0)
            {
                if (string.IsNullOrWhiteSpace(_selectedInstanceId) || !_instances.Any(i => i.Id == _selectedInstanceId))
                    _selectedInstanceId = _instances.FirstOrDefault()?.Id;

                foreach (var inst in _instances)
                    inst.IsSelected = inst.Id == _selectedInstanceId;

                SaveInstances();
            }
        }
    }

    /// <summary>
    /// Lightweight disk check comparing instances.json metadata and directory names in instances/.
    /// Reloads and notifies <see cref="InstancesChanged"/> only when actual changes are detected.
    /// </summary>
    public bool SyncFromDiskIfChanged()
    {
        if (_disposed || Volatile.Read(ref _suppressWatcherCount) > 0)
            return false;

        var (storeWriteUtc, storeLength, dirNames) = ProbeDiskSnapshot();
        bool changed;
        bool dirsRemoved;
        lock (_lock)
        {
            bool storeChanged = storeWriteUtc != _lastKnownStoreWriteUtc || storeLength != _lastKnownStoreLength;
            bool dirsChanged = !dirNames.SequenceEqual(_lastKnownDirNames, StringComparer.OrdinalIgnoreCase);
            changed = storeChanged || dirsChanged;
            dirsRemoved = dirsChanged && _lastKnownDirNames.Any(old => !dirNames.Contains(old, StringComparer.OrdinalIgnoreCase));
        }

        if (!changed)
            return false;

        LoadInstances();
        if (dirsRemoved)
            PruneDeletedInstancesDirEntries();
        if (!_disposed)
            InstancesChanged?.Invoke();

        return true;
    }

    private (DateTime storeWriteUtc, long storeLength, string[] dirNames) ProbeDiskSnapshot()
    {
        DateTime writeUtc = default;
        long length = -1;
        try
        {
            if (File.Exists(_instancesFilePath))
            {
                var info = new FileInfo(_instancesFilePath);
                writeUtc = info.LastWriteTimeUtc;
                length = info.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"InstanceService store probe warning: {ex.Message}");
        }

        string[] dirs = Array.Empty<string>();
        try
        {
            if (Directory.Exists(_instancesDir))
            {
                dirs = Directory.GetDirectories(_instancesDir)
                    .Select(Path.GetFileName)
                    .Where(n => !string.IsNullOrEmpty(n) && !IsLauncherReservedSubdir(n))
                    .Select(n => n!)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"InstanceService directory probe warning: {ex.Message}");
        }

        return (writeUtc, length, dirs);
    }

    private bool IsLauncherReservedSubdir(string dirName) =>
        dirName.StartsWith(".zenith_", StringComparison.OrdinalIgnoreCase) ||
        dirName.StartsWith(".install-", StringComparison.OrdinalIgnoreCase) ||
        dirName.StartsWith(".deleting-", StringComparison.OrdinalIgnoreCase);

    private void CaptureDiskSnapshotLocked()
    {
        var (writeUtc, length, dirs) = ProbeDiskSnapshot();
        _lastKnownStoreWriteUtc = writeUtc;
        _lastKnownStoreLength = length;
        _lastKnownDirNames = dirs;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        lock (_watcherGate)
        {
            try
            {
                _watcherDebounceCts?.Cancel();
                _watcherDebounceCts?.Dispose();
            }
            catch (ObjectDisposedException) { }
            _watcherDebounceCts = null;

            DisposeWatcherSafe(ref _watcher);
            DisposeWatcherSafe(ref _storeWatcher);
        }
        GC.SuppressFinalize(this);
    }
}
