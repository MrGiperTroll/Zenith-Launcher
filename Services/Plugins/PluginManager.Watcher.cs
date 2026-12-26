using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;

namespace ZenithLauncher.Services.Plugins;

public sealed partial class PluginManager
{
    private const int WatcherDebounceMs = 450;

    private readonly object _watcherGate = new();
    private FileSystemWatcher? _pluginsWatcher;
    private CancellationTokenSource? _watcherDebounceCts;
    private string _watchedPluginsDir = string.Empty;
    private string _watchedPluginsDirPrefix = string.Empty;
    private HashSet<string> _trackedPluginSubdirs = new(StringComparer.OrdinalIgnoreCase);
    private int _suppressWatcherCount;
    private long _suppressWatcherUntilTicks;
    private int _watcherReloadCount;

    internal int WatcherReloadCount => Volatile.Read(ref _watcherReloadCount);

    private void StartPluginsWatcher()
    {
        if (_isDisposed)
            return;

        StopPluginsWatcher(resetSuppress: false);

        try
        {
            var fullDir = Path.GetFullPath(ZenithPaths.PluginsDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Directory.CreateDirectory(fullDir);

            var watcher = new FileSystemWatcher(fullDir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName |
                               NotifyFilters.DirectoryName |
                               NotifyFilters.LastWrite |
                               NotifyFilters.Size
            };

            watcher.Created += OnPluginsWatcherChanged;
            watcher.Changed += OnPluginsWatcherChanged;
            watcher.Deleted += OnPluginsWatcherChanged;
            watcher.Renamed += OnPluginsWatcherRenamed;
            watcher.Error += OnPluginsWatcherError;

            lock (_watcherGate)
            {
                if (_isDisposed)
                {
                    watcher.Dispose();
                    return;
                }

                _watchedPluginsDir = fullDir;
                _watchedPluginsDirPrefix = fullDir + Path.DirectorySeparatorChar;
                _pluginsWatcher = watcher;
            }

            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[PluginManager] FileSystemWatcher disabled: {ex.Message}");
        }
    }

    private void StopPluginsWatcher(bool resetSuppress = true)
    {
        FileSystemWatcher? watcherToDispose;
        lock (_watcherGate)
        {
            _watcherDebounceCts?.Cancel();
            _watcherDebounceCts?.Dispose();
            _watcherDebounceCts = null;

            watcherToDispose = _pluginsWatcher;
            _pluginsWatcher = null;
        }

        if (watcherToDispose != null)
        {
            try { watcherToDispose.EnableRaisingEvents = false; } catch { /* ignore */ }
            watcherToDispose.Created -= OnPluginsWatcherChanged;
            watcherToDispose.Changed -= OnPluginsWatcherChanged;
            watcherToDispose.Deleted -= OnPluginsWatcherChanged;
            watcherToDispose.Renamed -= OnPluginsWatcherRenamed;
            watcherToDispose.Error -= OnPluginsWatcherError;
            try { watcherToDispose.Dispose(); } catch { /* ignore */ }
        }

        if (resetSuppress)
        {
            Interlocked.Exchange(ref _suppressWatcherCount, 0);
            Interlocked.Exchange(ref _suppressWatcherUntilTicks, 0);
        }
    }

    private void BeginSuppressWatcher()
    {
        Interlocked.Increment(ref _suppressWatcherCount);
        Interlocked.Exchange(ref _suppressWatcherUntilTicks, Environment.TickCount64 + 1000);
        CancelPendingWatcherReload();
    }

    private void EndSuppressWatcher()
    {
        Interlocked.Exchange(ref _suppressWatcherUntilTicks, Environment.TickCount64 + 150);
        if (Interlocked.Decrement(ref _suppressWatcherCount) < 0)
            Interlocked.Exchange(ref _suppressWatcherCount, 0);
    }

    private bool IsWatcherSuppressed() =>
        Volatile.Read(ref _suppressWatcherCount) > 0 ||
        Environment.TickCount64 < Volatile.Read(ref _suppressWatcherUntilTicks);

    private void CancelPendingWatcherReload()
    {
        lock (_watcherGate)
        {
            _watcherDebounceCts?.Cancel();
            _watcherDebounceCts?.Dispose();
            _watcherDebounceCts = null;
        }
    }

    private void UpdateTrackedPluginSubdirs(IEnumerable<(string FilePath, IPluginRuntime Runtime)> candidates)
    {
        var tracked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = _watchedPluginsDir;
        if (string.IsNullOrEmpty(root))
        {
            root = Path.GetFullPath(ZenithPaths.PluginsDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        foreach (var (filePath, _) in candidates)
        {
            try
            {
                var parent = Path.GetDirectoryName(Path.GetFullPath(filePath))?
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.IsNullOrEmpty(parent) &&
                    !string.Equals(parent, root, StringComparison.OrdinalIgnoreCase))
                {
                    tracked.Add(parent);
                }
            }
            catch
            {
                // Ignore malformed paths
            }
        }

        lock (_watcherGate)
        {
            _trackedPluginSubdirs = tracked;
        }
    }

    private bool IsTrackedPluginSubdir(string normalizedDirPath)
    {
        var trimmed = normalizedDirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        lock (_watcherGate)
        {
            return _trackedPluginSubdirs.Contains(trimmed);
        }
    }

    private void OnPluginsWatcherChanged(object sender, FileSystemEventArgs e)
    {
        if (_isDisposed || IsWatcherSuppressed() || !IsWatchingCurrentPluginsDir())
            return;

        if (!IsRelevantWatcherPath(e.ChangeType, e.FullPath))
            return;

        ScheduleWatcherReload();
    }

    private void OnPluginsWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (_isDisposed || IsWatcherSuppressed() || !IsWatchingCurrentPluginsDir())
            return;

        bool relevant = IsRelevantWatcherPath(WatcherChangeTypes.Created, e.FullPath) ||
                        IsRelevantWatcherPath(WatcherChangeTypes.Deleted, e.OldFullPath);
        if (!relevant)
            return;

        ScheduleWatcherReload();
    }

    private void OnPluginsWatcherError(object sender, ErrorEventArgs e)
    {
        if (_isDisposed || !IsWatchingCurrentPluginsDir())
            return;

        LauncherLog.Warn($"[PluginManager] FileSystemWatcher error: {e.GetException().Message}");
        if (!IsWatcherSuppressed())
            ScheduleWatcherReload();
    }

    private bool IsWatchingCurrentPluginsDir()
    {
        try
        {
            var current = Path.GetFullPath(ZenithPaths.PluginsDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            lock (_watcherGate)
            {
                return !string.IsNullOrEmpty(_watchedPluginsDir) &&
                       string.Equals(_watchedPluginsDir, current, StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            return false;
        }
    }

    private bool IsRelevantWatcherPath(WatcherChangeTypes changeType, string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string normalized;
        try
        {
            normalized = Path.GetFullPath(rawPath);
        }
        catch
        {
            return false;
        }

        string prefix;
        lock (_watcherGate)
        {
            prefix = _watchedPluginsDirPrefix;
        }

        if (string.IsNullOrEmpty(prefix) ||
            !normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var relative = normalized[prefix.Length..];
        var segments = relative.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        // Discovery inspects root plugins/ and managed bundle artifacts under plugins/<id>/ up to depth 6.
        if (segments.Length is 0 or > 6)
            return false;

        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (segments[i].StartsWith(".", StringComparison.Ordinal))
                return false;
        }

        var fileName = segments[^1];
        if (IsAlwaysIgnoredWatcherFileName(fileName))
            return false;

        if (segments.Length == 1)
        {
            if (IsPluginArtifactFileName(fileName, allowJs: true))
                return changeType == WatcherChangeTypes.Deleted || !Directory.Exists(normalized);

            if (changeType == WatcherChangeTypes.Created && Directory.Exists(normalized))
                return DirectoryContainsManagedArtifact(normalized);

            if (changeType == WatcherChangeTypes.Deleted)
                return IsTrackedPluginSubdir(normalized);

            return false;
        }

        // Depth >= 2: plugins/<id>/... — pinned managed bundle artifacts affect discovery and bundle hash.
        if (changeType != WatcherChangeTypes.Deleted && Directory.Exists(normalized))
            return false;

        return IsPluginArtifactFileName(fileName, allowJs: false);
    }

    private static bool IsAlwaysIgnoredWatcherFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return true;

        if (fileName.StartsWith(".", StringComparison.Ordinal) ||
            fileName.StartsWith("~", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(fileName, "PLUGINS_AI_GUIDE.md", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "plugins_state.json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "config.json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "ZenithLauncher.PluginApi.dll", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPluginArtifactFileName(string fileName, bool allowJs)
    {
        if (allowJs && fileName.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            return true;

        return DotNetPluginRuntime.IsPinnedBundleArtifact(fileName);
    }

    private static bool DirectoryContainsManagedArtifact(string dirPath)
    {
        try
        {
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((dirPath, 0));
            while (stack.Count > 0)
            {
                var (currentDir, depth) = stack.Pop();
                if (depth > 5)
                    continue;
                if ((new DirectoryInfo(currentDir).Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                foreach (var file in Directory.EnumerateFiles(currentDir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(file);
                    if (!IsAlwaysIgnoredWatcherFileName(name) && IsPluginArtifactFileName(name, allowJs: false))
                        return true;
                }

                foreach (var sub in Directory.EnumerateDirectories(currentDir, "*", SearchOption.TopDirectoryOnly))
                {
                    if (Path.GetFileName(sub).StartsWith(".", StringComparison.Ordinal))
                        continue;
                    stack.Push((sub, depth + 1));
                }
            }
        }
        catch
        {
            // Ignore transient directory access races during moves/copies
        }

        return false;
    }

    private void ScheduleWatcherReload()
    {
        CancellationToken token;
        lock (_watcherGate)
        {
            if (_isDisposed)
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
                if (token.IsCancellationRequested || _isDisposed || IsWatcherSuppressed())
                    return;

                await WaitForPluginArtifactsReadableAsync(token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _isDisposed || IsWatcherSuppressed())
                    return;

                await ExecuteWatcherReloadOnDispatcherAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Debounced by a newer filesystem event or disposed
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[PluginManager] Watcher reload error: {ex.Message}");
            }
        }, token);
    }

    private async Task WaitForPluginArtifactsReadableAsync(CancellationToken token)
    {
        var pluginsDir = ZenithPaths.PluginsDir;
        if (!Directory.Exists(pluginsDir))
            return;

        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (token.IsCancellationRequested || _isDisposed)
                return;

            if (!HasLockedPluginArtifact(pluginsDir))
                return;

            await Task.Delay(100, token).ConfigureAwait(false);
        }
    }

    private static bool HasLockedPluginArtifact(string pluginsDir)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(pluginsDir, "*.*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (!IsAlwaysIgnoredWatcherFileName(name) &&
                    IsPluginArtifactFileName(name, allowJs: true) &&
                    !CanOpenForSharedRead(file))
                {
                    return true;
                }
            }

            var stack = new Stack<(string Dir, int Depth)>();
            foreach (var subDir in Directory.EnumerateDirectories(pluginsDir))
            {
                if (Path.GetFileName(subDir).StartsWith(".", StringComparison.Ordinal))
                    continue;
                stack.Push((subDir, 1));
            }
            while (stack.Count > 0)
            {
                var (currentDir, depth) = stack.Pop();
                if (depth > 6)
                    continue;
                if ((new DirectoryInfo(currentDir).Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                foreach (var file in Directory.EnumerateFiles(currentDir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(file);
                    if (!IsAlwaysIgnoredWatcherFileName(name) &&
                        IsPluginArtifactFileName(name, allowJs: false) &&
                        !CanOpenForSharedRead(file))
                    {
                        return true;
                    }
                }
                foreach (var child in Directory.EnumerateDirectories(currentDir, "*", SearchOption.TopDirectoryOnly))
                {
                    if (Path.GetFileName(child).StartsWith(".", StringComparison.Ordinal))
                        continue;
                    stack.Push((child, depth + 1));
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static bool CanOpenForSharedRead(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch
        {
            return true;
        }
    }

    private Task ExecuteWatcherReloadOnDispatcherAsync()
    {
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            RunWatcherReloadCore();
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(RunWatcherReloadCore).GetTask();
    }

    private void RunWatcherReloadCore()
    {
        if (_isDisposed || IsWatcherSuppressed() || _host == null || !IsWatchingCurrentPluginsDir())
            return;

        ReloadPlugins();
        Interlocked.Increment(ref _watcherReloadCount);
    }
}
