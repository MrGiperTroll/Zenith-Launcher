using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Active-tab FileSystemWatcher coordination for instance content folders
/// (mods, resourcepacks, shaderpacks, and per-world datapacks) plus
/// window-activation refresh handling.
/// </summary>
public partial class EditInstanceViewModel
{
    private const int DataPacksWatcherDebounceMs = 350;

    private readonly object _dataPacksWatcherGate = new();
    private FileSystemWatcher? _dataPacksWatcher;
    private CancellationTokenSource? _dataPacksWatcherCts;
    private string? _dataPacksWatchedFolder;

    private void UpdateActiveContentWatchers()
    {
        if (_disposed)
        {
            ModList.SetWatcherActive(false);
            ResourcePackList.SetWatcherActive(false);
            ShaderList.SetWatcherActive(false);
            SetDataPacksWatcherActive(false);
            return;
        }

        ModList.SetWatcherActive(IsModsTab);
        ResourcePackList.SetWatcherActive(IsResourcePacksTab);
        ShaderList.SetWatcherActive(IsShaderPacksTab);
        SetDataPacksWatcherActive(IsDataPacksTab);
    }

    /// <summary>
    /// Quietly refreshes the currently active content tab on window activation
    /// and attaches its folder watcher if the user created the folder manually in Explorer.
    /// </summary>
    public void RefreshActiveContentTabIfNeeded()
    {
        if (_disposed)
            return;

        UpdateActiveContentWatchers();

        switch (SelectedTab)
        {
            case "Mods":
                if (HasModsSupport)
                    _ = ModList.RefreshAsync();
                break;
            case "Resource Packs":
                _ = ResourcePackList.RefreshAsync();
                break;
            case "Shader Packs":
                if (HasShaderSupport)
                    _ = ShaderList.RefreshAsync();
                break;
            case "Data Packs":
                RefreshAvailableWorlds();
                RefreshDataPacks();
                UpdateActiveContentWatchers();
                break;
            case "Worlds":
                _ = WorldList.RefreshAsync();
                break;
            case "Screenshots":
                _ = ScreenshotList.RefreshAsync();
                break;
        }
    }

    private void SetDataPacksWatcherActive(bool active)
    {
        lock (_dataPacksWatcherGate)
        {
            if (_disposed || !active || string.IsNullOrWhiteSpace(SelectedWorld))
            {
                StopDataPacksWatcherLocked();
                return;
            }

            var folder = Path.Combine(Instance.Path, "saves", SelectedWorld, "datapacks");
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
            if (!_disposed && IsDataPacksTab && !string.IsNullOrWhiteSpace(_dataPacksWatchedFolder))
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

                if (Application.Current != null)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed && IsDataPacksTab)
                            RefreshDataPacks();
                    });
                }
                else if (IsDataPacksTab)
                {
                    RefreshDataPacks();
                }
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

    private void DisposeContentWatchers()
    {
        lock (_dataPacksWatcherGate)
        {
            StopDataPacksWatcherLocked();
        }
    }
}
