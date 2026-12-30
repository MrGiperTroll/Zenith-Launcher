using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.ViewModels;

public enum ContentSortMode
{
    EnabledFirst,
    Name,
    Modified
}

/// <summary>
/// Core file-list coordinator for instance content directories: asynchronous
/// folder scanning, Modrinth metadata enrichment, debounced search, and sorting.
/// </summary>
public partial class FileListViewModel : ObservableObject, IDisposable
{
    private string _folder;
    private readonly bool _supportsDisable;
    private readonly bool _worldTarget;
    private readonly string[] _allowedExtensions;
    private readonly Action<string> _reportError;
    private readonly InstanceFileKind _kind;
    private string _instancePath;
    private List<InstanceFileEntry> _all = new();
    private CancellationTokenSource? _filterCts;
    private int _refreshToken;
    private bool _isDisposed;

    /// <summary>Called when a double-clicked entry should open the full project details page.</summary>
    public Action<InstanceFileEntry, InstanceFileKind>? OpenProjectDetails { get; set; }

    public string Title { get; }
    public string EmptyHint { get; }
    public bool SupportsDisable => _supportsDisable;

    public ObservableCollection<PluginInstanceActionItem> PluginToolbarActions { get; } = new();
    public bool HasPluginToolbarActions => PluginToolbarActions.Count > 0;
    public bool HasMoreActions => SupportsDisable || SupportsContentUpdates || HasPluginToolbarActions;

    public void RefreshPluginToolbarActions(IEnumerable<PluginInstanceActionItem> items)
    {
        PluginToolbarActions.Clear();
        foreach (var item in items)
            PluginToolbarActions.Add(item);
        OnPropertyChanged(nameof(HasPluginToolbarActions));
        OnPropertyChanged(nameof(HasMoreActions));
    }

    /// <summary>True when dropping a folder is meaningful for this section (worlds, resource packs, shader packs).</summary>
    public bool AcceptsFolders =>
        _worldTarget || _kind is InstanceFileKind.ResourcePack or InstanceFileKind.ShaderPack;

    public ObservableCollection<string> SortOptions { get; } = new()
    {
        "Name",
        "Enabled first",
        "Last modified"
    };

    [ObservableProperty]
    private string _selectedSortOption = "Name";

    partial void OnSelectedSortOptionChanged(string value) => ApplyFilter();

    [RelayCommand]
    private void SelectSort(string? option)
    {
        if (!string.IsNullOrWhiteSpace(option))
            SelectedSortOption = option;
    }

    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    [ObservableProperty]
    private string _searchQuery = "";

    partial void OnSearchQueryChanged(string value)
    {
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        _filterCts = new CancellationTokenSource();
        var token = _filterCts.Token;
        _ = DebouncedFilterAsync(token);
    }

    private async Task DebouncedFilterAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(300, token);
            if (token.IsCancellationRequested) return;
            ApplyFilter();
        }
        catch (OperationCanceledException) { }
    }

    [ObservableProperty]
    private bool _isDragOver;

    [ObservableProperty]
    private bool _isDragInvalid;

    public ObservableCollection<InstanceFileEntry> Entries { get; } = new();

    [ObservableProperty]
    private InstanceFileEntry? _selectedEntry;

    public bool IsDetailsOpen => SelectedEntry != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrimaryAction))]
    private string _primaryActionText = string.Empty;

    [ObservableProperty]
    private ICommand? _primaryActionCommand;

    [ObservableProperty]
    private object? _primaryActionCommandParameter;

    public bool HasPrimaryAction => !string.IsNullOrWhiteSpace(PrimaryActionText);

    partial void OnSelectedEntryChanged(InstanceFileEntry? value)
    {
        OnPropertyChanged(nameof(IsDetailsOpen));
    }

    [ObservableProperty]
    private string _countLabel = "0 items";

    public FileListViewModel(string title, string folder, bool supportsDisable, string emptyHint,
        Action<string> reportError, string[]? allowedExtensions = null, bool worldTarget = false,
        InstanceFileKind kind = InstanceFileKind.Generic, string instancePath = "")
    {
        Title = title;
        _folder = folder;
        _supportsDisable = supportsDisable;
        _worldTarget = worldTarget;
        EmptyHint = emptyHint;
        _reportError = reportError;
        _kind = kind;
        _instancePath = instancePath;
        _allowedExtensions = allowedExtensions ?? new[] { ".jar", ".zip", ".rar", ".7z" };
    }

    public bool IsGalleryMode => _kind == InstanceFileKind.Screenshot;

    public bool SupportsBackup => _kind == InstanceFileKind.World;

    internal void UpdateInstancePaths(string folder, string instancePath)
    {
        var changed = !string.Equals(_folder, folder, StringComparison.OrdinalIgnoreCase) ||
                      !string.Equals(_instancePath, instancePath, StringComparison.OrdinalIgnoreCase);
        _folder = folder;
        _instancePath = instancePath;
        if (changed)
            ++_refreshToken;
        lock (_watcherGate)
        {
            if (_watcherActive && !_disposed)
            {
                CancelWatcherDebounceLocked();
                DisposeWatcherSafe(ref _watcher);
                if (Directory.Exists(_folder))
                    StartWatcherLocked();
            }
        }
        if (changed && !_isDisposed && (_all.Count > 0 || _watcherActive))
            Refresh();
    }

    public void Refresh() => _ = RefreshAsync();

    [RelayCommand]
    private void RefreshList()
    {
        Refresh();
    }

    /// <summary>
    /// Re-reads the folder on a background thread so heavy metadata/zip reads
    /// never block the UI thread when switching tabs.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_isDisposed) return;
        var folder = _folder;
        var instancePath = _instancePath;
        var token = ++_refreshToken;
        var entries = await Task.Run(() => ReadEntries(folder, instancePath));
        if (_isDisposed || token != _refreshToken)
        {
            foreach (var entry in entries) entry.Dispose();
            return;
        }
        if (_all.Count == entries.Count && _all.Count > 0 &&
            _all.Select(x => x.FullPath).SequenceEqual(entries.Select(x => x.FullPath)) &&
            _all.Select(x => x.IsEnabled).SequenceEqual(entries.Select(x => x.IsEnabled)) &&
            _all.Select(x => x.ModifiedAt).SequenceEqual(entries.Select(x => x.ModifiedAt)) &&
            _all.Select(x => x.FileSize).SequenceEqual(entries.Select(x => x.FileSize)))
        {
            foreach (var entry in entries) entry.Dispose();
            return;
        }
        var previous = _all;
        _all = entries;
        ReapplyPendingUpdates();
        ApplyFilter();
        // Detach old cards before releasing their owned native bitmap resources.
        if (SelectedEntry is { } selected)
            SelectedEntry = entries.FirstOrDefault(entry => string.Equals(entry.FullPath, selected.FullPath, StringComparison.OrdinalIgnoreCase));
        if (IsGalleryMode) CloseLightbox();
        foreach (var entry in previous) entry.Dispose();
    }

    private List<InstanceFileEntry> ReadEntries(string folder, string instancePath)
    {
        var entries = new List<InstanceFileEntry>();
        if (!Directory.Exists(folder)) return entries;

        try
        {
            var installedMap = LoadInstalledMap(instancePath);
            foreach (var f in Directory.GetFiles(folder))
            {
                var isDisabled = Path.GetExtension(f).Equals(".disabled", StringComparison.OrdinalIgnoreCase);
                var effectivePath = isDisabled ? f[..^9] : f;
                var effectiveExt = Path.GetExtension(effectivePath);
                // Filter to only valid formats for this section (prevents .png sidecars showing as shaders etc.)
                if (_allowedExtensions.Length > 0 && !_allowedExtensions.Contains(effectiveExt, StringComparer.OrdinalIgnoreCase))
                    continue;

                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(f),
                    FullPath = f,
                    IsDirectory = false,
                    IsEnabled = !isDisabled,
                    ModifiedAt = SafeModified(f),
                    FileSize = SafeFileSize(f)
                };
                Enrich(entry, folder, instancePath, installedMap);
                entries.Add(entry);
            }
            foreach (var d in Directory.GetDirectories(folder))
            {
                var disabled = d.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(d),
                    FullPath = d,
                    IsDirectory = true,
                    IsEnabled = !disabled,
                    ModifiedAt = SafeModified(d)
                };
                Enrich(entry, folder, instancePath, installedMap);
                entries.Add(entry);
            }
        }
        catch (Exception ex)
        {
            ReportErrorOnUi($"Unable to read '{folder}': {ex.Message}");
        }
        return entries;
    }

    private void ReportErrorOnUi(string message)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            _reportError(message);
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _reportError(message));
    }

    private void Enrich(InstanceFileEntry entry, string folder, string instancePath, Dictionary<string, string>? installedMap = null)
    {
        if (_kind == InstanceFileKind.Generic) return;
        entry.Kind = _kind;
        entry.Title = entry.IsDirectory
            ? entry.Name.TrimEnd(Path.DirectorySeparatorChar)
            : Path.GetFileNameWithoutExtension(entry.Name);
        if (_kind == InstanceFileKind.Screenshot) entry.Title = entry.Name;
        try
        {
            ContentMetadataReader.Enrich(entry);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to read metadata for '{entry.FullPath}'", ex);
        }

        // Look up Modrinth project ID from the installed registry
        if (!entry.IsDirectory && !string.IsNullOrEmpty(instancePath))
        {
            var map = installedMap ?? LoadInstalledMap(instancePath);
            var effectiveName = entry.Name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                ? entry.Name[..^".disabled".Length]
                : entry.Name;
            var worldPrefix = _kind == InstanceFileKind.DataPack
                ? $"world:{Uri.EscapeDataString(Path.GetFileName(Path.GetDirectoryName(folder) ?? ""))}:"
                : null;

            foreach (var kvp in map)
            {
                if (!string.Equals(kvp.Value, entry.Name, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(kvp.Value, effectiveName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var key = kvp.Key;
                if (key.StartsWith("world:", StringComparison.OrdinalIgnoreCase))
                {
                    if (worldPrefix == null || !key.StartsWith(worldPrefix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    key = key[worldPrefix.Length..];
                }

                if (key.StartsWith("cf-", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (key.StartsWith("mr:", StringComparison.OrdinalIgnoreCase))
                    key = key[3..];
                else if (key.Length > 0 && key.All(char.IsDigit))
                    continue;

                if (!string.IsNullOrWhiteSpace(key))
                {
                    entry.ModrinthProjectId = key;
                    break;
                }
            }
        }
    }

    private static Dictionary<string, string> LoadInstalledMap(string instancePath)
    {
        if (string.IsNullOrEmpty(instancePath)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            return ContentInstalledRegistry.LoadMap(instancePath);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to load installed registry for '{instancePath}': {ex.Message}");
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static DateTime SafeModified(string path)
    {
        try { return File.GetLastWriteTime(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }

    private static long SafeFileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return -1; }
    }

    private void ApplyFilter()
    {
        IEnumerable<InstanceFileEntry> items = _all;

        var q = SearchQuery?.Trim();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var ql = q.ToLowerInvariant();
            items = items.Where(e => e.Name.Contains(ql, StringComparison.OrdinalIgnoreCase) ||
                e.Title.Contains(ql, StringComparison.OrdinalIgnoreCase));
        }

        items = SelectedSortOption switch
        {
            "Last modified" => items.OrderByDescending(e => e.ModifiedAt).ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
            "Name" => items.OrderBy(e => e.Title, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderByDescending(e => e.IsEnabled).ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
        };

        Entries.Clear();
        foreach (var e in items)
            Entries.Add(e);

        CountLabel = string.Format(L10n.T("fl_items"), Entries.Count);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        ++_refreshToken; // In-flight background scans must dispose, never republish, their previews.
        DisposeWatcher();
        DisposeUpdates();
        try { _filterCts?.Cancel(); _filterCts?.Dispose(); }
        catch (ObjectDisposedException) { }
        _filterCts = null;
        OpenProjectDetails = null;

        foreach (var entry in _all)
        {
            entry.Dispose();
        }
        _all.Clear();

        foreach (var entry in Entries)
        {
            entry.Dispose();
        }
        Entries.Clear();
        SelectedEntry = null;
        CloseLightbox();
        try { LightboxImage?.Dispose(); }
        catch (ObjectDisposedException) { }
        LightboxImage = null;
        GC.SuppressFinalize(this);
    }
}
