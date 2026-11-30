using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

public enum ContentSortMode
{
    EnabledFirst,
    Name,
    Modified
}

public partial class FileListViewModel : ObservableObject, IDisposable
{
    private readonly string _folder;
    private readonly bool _supportsDisable;
    private readonly bool _worldTarget;
    private readonly string[] _allowedExtensions;
    private readonly Action<string> _reportError;
    private readonly InstanceFileKind _kind;
    private readonly string _instancePath;
    private List<InstanceFileEntry> _all = new();

    /// <summary>Called when a double-clicked entry should open the full project details page.</summary>
    public Action<InstanceFileEntry, InstanceFileKind>? OpenProjectDetails { get; set; }

    public string Title { get; }
    public string EmptyHint { get; }
    public bool SupportsDisable => _supportsDisable;

    public ObservableCollection<Services.Plugins.PluginInstanceActionItem> PluginToolbarActions { get; } = new();
    public bool HasPluginToolbarActions => PluginToolbarActions.Count > 0;

    public void RefreshPluginToolbarActions(IEnumerable<Services.Plugins.PluginInstanceActionItem> items)
    {
        PluginToolbarActions.Clear();
        foreach (var item in items)
            PluginToolbarActions.Add(item);
        OnPropertyChanged(nameof(HasPluginToolbarActions));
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

    private CancellationTokenSource? _filterCts;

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
    private System.Windows.Input.ICommand? _primaryActionCommand;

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

    public void Refresh() => _ = RefreshAsync();

    private int _refreshToken;

    /// <summary>
    /// Re-reads the folder on a background thread so heavy metadata/zip reads
    /// never block the UI thread when switching tabs.
    /// </summary>
    public async Task RefreshAsync()
    {
        var token = ++_refreshToken;
        var entries = await Task.Run(ReadEntries);
        if (token != _refreshToken) return;
        if (_all.Count == entries.Count && _all.Count > 0 &&
            _all.Select(x => x.FullPath).SequenceEqual(entries.Select(x => x.FullPath)) &&
            _all.Select(x => x.IsEnabled).SequenceEqual(entries.Select(x => x.IsEnabled)))
        {
            return;
        }
        _all = entries;
        ApplyFilter();
    }

    private List<InstanceFileEntry> ReadEntries()
    {
        var entries = new List<InstanceFileEntry>();
        if (!Directory.Exists(_folder)) return entries;

        try
        {
            var installedMap = LoadInstalledMap();
            foreach (var f in Directory.GetFiles(_folder))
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
                    ModifiedAt = SafeModified(f)
                };
                Enrich(entry, installedMap);
                entries.Add(entry);
            }
            foreach (var d in Directory.GetDirectories(_folder))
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
                Enrich(entry, installedMap);
                entries.Add(entry);
            }
        }
        catch (Exception ex)
        {
            _reportError($"Unable to read '{_folder}': {ex.Message}");
        }
        return entries;
    }

    private void Enrich(InstanceFileEntry entry, Dictionary<string, string>? installedMap = null)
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
        if (!entry.IsDirectory && !string.IsNullOrEmpty(_instancePath))
        {
            var map = installedMap ?? LoadInstalledMap();
            foreach (var kvp in map)
            {
                if (string.Equals(kvp.Value, entry.Name, StringComparison.OrdinalIgnoreCase))
                {
                    entry.ModrinthProjectId = kvp.Key;
                    break;
                }
            }
        }
    }

    private Dictionary<string, string> LoadInstalledMap()
    {
        if (string.IsNullOrEmpty(_instancePath)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_instancePath)))[..12];
        var path = Path.Combine(ZenithPaths.AppDataDir, "cache", "installed", $"{hash}.json");
        if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var raw = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(path), LauncherJsonContext.Default.DictionaryStringString);
            return raw != null ? new Dictionary<string, string>(raw, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        }
        catch { return new(StringComparer.OrdinalIgnoreCase); }
    }

    private string FindProjectIdByFileName(string fileName)
    {
        var map = LoadInstalledMap();
        foreach (var kvp in map)
        {
            if (string.Equals(kvp.Value, fileName, StringComparison.OrdinalIgnoreCase))
                return kvp.Key;
            // Also check without .disabled extension
            if (fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(kvp.Value, fileName[..^9], StringComparison.OrdinalIgnoreCase))
                return kvp.Key;
        }
        return "";
    }

    private static DateTime SafeModified(string path)
    {
        try { return File.GetLastWriteTime(path); }
        catch { return DateTime.MinValue; }
    }

    private void ApplyFilter()
    {
        IEnumerable<InstanceFileEntry> items = _all;

        var q = SearchQuery?.Trim();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var ql = q.ToLowerInvariant();
            items = items.Where(e => e.Name.ToLowerInvariant().Contains(ql));
        }

        items = SelectedSortOption switch
        {
            "Last modified" => items.OrderByDescending(e => e.ModifiedAt).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
            "Name" => items.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderByDescending(e => e.IsEnabled).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
        };

        Entries.Clear();
        foreach (var e in items)
            Entries.Add(e);

        CountLabel = string.Format(L10n.T("fl_items"), Entries.Count);
    }

    [RelayCommand]
    private void ToggleFile(InstanceFileEntry entry)
    {
        if (entry == null) return;
        try
        {
            string currentPath = entry.FullPath;
            bool isCurrentlyDisabled = currentPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);

            if (!isCurrentlyDisabled && !File.Exists(currentPath) && !Directory.Exists(currentPath))
            {
                if (File.Exists(currentPath + ".disabled") || Directory.Exists(currentPath + ".disabled"))
                {
                    isCurrentlyDisabled = true;
                    currentPath += ".disabled";
                }
            }

            if (isCurrentlyDisabled)
            {
                var target = currentPath[..^9];
                if (!File.Exists(target) && !Directory.Exists(target))
                {
                    if (Directory.Exists(currentPath)) Directory.Move(currentPath, target);
                    else File.Move(currentPath, target);
                }
                entry.FullPath = target;
                entry.Name = Path.GetFileName(target);
                entry.IsEnabled = true;
            }
            else if (_supportsDisable)
            {
                var target = currentPath + ".disabled";
                if (!File.Exists(target) && !Directory.Exists(target))
                {
                    if (Directory.Exists(currentPath)) Directory.Move(currentPath, target);
                    else File.Move(currentPath, target);
                }
                entry.FullPath = target;
                entry.Name = Path.GetFileName(target);
                entry.IsEnabled = false;
            }

        }
        catch (Exception ex)
        {
            _reportError(string.Format(L10n.T("fl_toggle_failed"), entry.Name, ex.Message));
            bool onDiskEnabled = !entry.FullPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            entry.IsEnabled = onDiskEnabled;
        }
        ApplyFilter();
    }

    [ObservableProperty]
    private bool _isDeleteConfirmOpen;

    [ObservableProperty]
    private InstanceFileEntry? _pendingDeleteEntry;

    public string PendingDeleteName => PendingDeleteEntry?.DisplayName ?? PendingDeleteEntry?.Name ?? "";

    [RelayCommand]
    public void RequestDeleteFile(InstanceFileEntry? entry)
    {
        if (entry == null) return;
        PendingDeleteEntry = entry;
        OnPropertyChanged(nameof(PendingDeleteName));
        IsDeleteConfirmOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteFile()
    {
        PendingDeleteEntry = null;
        IsDeleteConfirmOpen = false;
    }

    [RelayCommand]
    public async Task ConfirmDeleteFileAsync()
    {
        var entry = PendingDeleteEntry;
        IsDeleteConfirmOpen = false;
        PendingDeleteEntry = null;
        if (entry == null) return;

        await Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(entry.FullPath)) Directory.Delete(entry.FullPath, true);
                else if (File.Exists(entry.FullPath)) File.Delete(entry.FullPath);
            }
            catch (Exception ex)
            {
                _reportError($"Failed to delete {entry.Name}: {ex.Message}");
            }
        });

        Refresh();
    }

    [RelayCommand]
    private void DeleteFile(InstanceFileEntry entry) => RequestDeleteFile(entry);

    [RelayCommand]
    private void EnableAll()
    {
        foreach (var e in _all.Where(e => !e.IsEnabled).ToList())
            ToggleFile(e);
    }

    [RelayCommand]
    private void DisableAll()
    {
        if (!_supportsDisable) return;
        foreach (var e in _all.Where(e => e.IsEnabled).ToList())
            ToggleFile(e);
    }

    [RelayCommand]
    private void RefreshList()
    {
        Refresh();
    }

    [RelayCommand]
    public async Task ImportFilesAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = string.Format(L10n.T("dlg_import_fmt"), Title),
            AllowMultiple = true
        });

        if (files != null && files.Count > 0)
        {
            ImportPaths(files.Select(f => f.Path.LocalPath));
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            if (!FolderOpener.EnsureAndOpen(_folder))
                _reportError("Folder path is empty or invalid.");
        }
        catch (Exception ex)
        {
            _reportError($"Failed to open folder: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenFile(InstanceFileEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.FullPath)) return;
        try
        {
            if (!File.Exists(entry.FullPath))
            {
                _reportError($"File not found: {entry.FullPath}");
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = entry.FullPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _reportError($"Failed to open {entry.Name}: {ex.Message}");
        }
    }

    [RelayCommand]
    private void LocateFile(InstanceFileEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.FullPath)) return;
        try
        {
            var path = entry.FullPath;
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true, Verb = "open" });
                return;
            }
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
            _reportError($"Opened location of {entry.Title}.");
        }
        catch (Exception ex)
        {
            _reportError($"Failed to locate {entry.Title}: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ShowDetails(InstanceFileEntry entry)
    {
        if (entry == null) return;

        if (_kind == InstanceFileKind.Screenshot)
        {
            OpenLightbox(entry);
            return;
        }

        if (OpenProjectDetails != null)
        {
            OpenProjectDetails(entry, _kind);
            return;
        }

        SelectedEntry = entry;
    }

    [ObservableProperty] private bool _isLightboxOpen;
    [ObservableProperty] private InstanceFileEntry? _currentLightboxEntry;
    [ObservableProperty] private Avalonia.Media.Imaging.Bitmap? _lightboxImage;

    partial void OnCurrentLightboxEntryChanged(InstanceFileEntry? value)
    {
        var old = LightboxImage;
        LightboxImage = null;
        try { old?.Dispose(); } catch { }

        if (value == null || string.IsNullOrWhiteSpace(value.FullPath) || !File.Exists(value.FullPath))
            return;

        try
        {
            using var fs = File.OpenRead(value.FullPath);
            LightboxImage = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(fs, 1920, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        }
        catch
        {
            LightboxImage = null;
        }
    }

    [RelayCommand]
    public void OpenLightbox(InstanceFileEntry? entry)
    {
        if (entry == null) return;
        CurrentLightboxEntry = entry;
        IsLightboxOpen = true;
    }

    [RelayCommand]
    public void CloseLightbox()
    {
        IsLightboxOpen = false;
        CurrentLightboxEntry = null;
    }

    [RelayCommand]
    public void NextLightbox()
    {
        if (CurrentLightboxEntry == null || Entries.Count == 0) return;
        var idx = Entries.IndexOf(CurrentLightboxEntry);
        if (idx >= 0 && idx < Entries.Count - 1)
        {
            CurrentLightboxEntry = Entries[idx + 1];
        }
        else if (Entries.Count > 0)
        {
            CurrentLightboxEntry = Entries[0];
        }
    }

    [RelayCommand]
    public void PrevLightbox()
    {
        if (CurrentLightboxEntry == null || Entries.Count == 0) return;
        var idx = Entries.IndexOf(CurrentLightboxEntry);
        if (idx > 0)
        {
            CurrentLightboxEntry = Entries[idx - 1];
        }
        else if (Entries.Count > 0)
        {
            CurrentLightboxEntry = Entries[Entries.Count - 1];
        }
    }

    [RelayCommand]
    private void BackFromDetails() => SelectedEntry = null;

    public bool IsValidImportPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (Directory.Exists(path)) return AcceptsFolders;
            if (!File.Exists(path)) return false;
            var ext = Path.GetExtension(path);
            return _allowedExtensions.Length == 0 || _allowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Counts how many of the dropped paths are acceptable for this section.</summary>
    public (int Valid, int Invalid) EvaluateDropPaths(IEnumerable<string> paths)
    {
        var valid = 0;
        var invalid = 0;
        foreach (var p in paths)
        {
            if (IsValidImportPath(p)) valid++;
            else invalid++;
        }
        return (valid, invalid);
    }

    public void SetDragState(bool hasFiles, bool hasValid)
    {
        IsDragOver = hasFiles && hasValid;
        IsDragInvalid = hasFiles && !hasValid;
    }

    /// <summary>Zips a world folder into an adjacent 'backups' directory (sibling of the saves folder).</summary>
    [RelayCommand]
    private void BackupFile(InstanceFileEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.FullPath) || !Directory.Exists(entry.FullPath)) return;
        try
        {
            var parent = Directory.GetParent(_folder)?.FullName ?? "";
            var backupRoot = Path.Combine(parent, "backups");
            Directory.CreateDirectory(backupRoot);

            var name = Path.GetFileName(entry.FullPath.TrimEnd(Path.DirectorySeparatorChar));
            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');

            var dest = Path.Combine(backupRoot, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.zip");
            if (File.Exists(dest)) File.Delete(dest);

            ZipFile.CreateFromDirectory(entry.FullPath, dest, CompressionLevel.Optimal, false);
            _reportError($"World backup created: {dest}");
        }
        catch (Exception ex)
        {
            _reportError($"Backup of {entry.Name} failed: {ex.Message}");
        }
    }

    public void ImportPaths(IEnumerable<string> paths)
    {
        var imported = 0;
        var ignored = 0;
        var invalid = 0;
        try
        {
            Directory.CreateDirectory(_folder);
            foreach (var path in paths)
            {
                try
                {
                    if (!IsValidImportPath(path))
                    {
                        invalid++;
                        continue;
                    }
                    if (Directory.Exists(path))
                    {
                        if (Path.GetDirectoryName(path)?.TrimEnd(Path.DirectorySeparatorChar)
                            .Equals(_folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) == true)
                            continue;

                        if (_worldTarget)
                        {
                            var dst = Path.Combine(_folder, Path.GetFileName(path));
                            if (!Directory.Exists(dst))
                            {
                                CopyDirectoryRecursive(path, dst);
                                imported++;
                            }
                            else ignored++;
                        }
                        else if (Path.GetFileName(path).EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                        {
                            ignored++;
                        }
                        else
                        {
                            var dst = Path.Combine(_folder, Path.GetFileName(path));
                            if (!Directory.Exists(dst))
                            {
                                CopyDirectoryRecursive(path, dst);
                                imported++;
                            }
                            else ignored++;
                        }
                        continue;
                    }

                    if (!File.Exists(path)) { ignored++; continue; }

                    var ext = Path.GetExtension(path);
                    if (_allowedExtensions.Length > 0 && !_allowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    {
                        ignored++;
                        continue;
                    }

                    var target = Path.Combine(_folder, Path.GetFileName(path));
                    if (_worldTarget && ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        if (ImportWorldZip(path)) imported++;
                        else ignored++;
                        continue;
                    }

                    if (File.Exists(target)) { ignored++; continue; }
                    File.Copy(path, target);
                    imported++;
                }
                catch (Exception ex)
                {
                    _reportError(string.Format(L10n.T("fl_import_item_failed"), Path.GetFileName(path), ex.Message));
                }
            }
        }
        catch (Exception ex)
        {
            _reportError(string.Format(L10n.T("fl_import_failed"), ex.Message));
        }
        Refresh();

        if (imported > 0)
        {
            var itemsStr = string.Format(L10n.T("fl_items"), imported);
            var msg = string.Format(L10n.T("fl_imported_summary"), itemsStr, Title);
            if (invalid > 0) msg += " " + string.Format(L10n.T("fl_imported_skipped"), invalid);
            _reportError(msg);
        }
        else if (ignored > 0 || invalid > 0)
        {
            var bits = new List<string>();
            if (ignored > 0) bits.Add(string.Format(L10n.T("fl_already_present_n"), ignored));
            if (invalid > 0) bits.Add(string.Format(L10n.T("fl_invalid_format_n"), invalid));
            _reportError(string.Format(L10n.T("fl_nothing_imported"), string.Join(", ", bits)));
        }
    }

    private bool ImportWorldZip(string zipPath)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"zenith_world_{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            ZipHelper.SafeExtractZip(zipPath, temp, overwriteFiles: true);

            var topLevel = Directory.GetDirectories(temp)
                .OrderByDescending(d => Directory.Exists(Path.Combine(d, "level.dat")))
                .ThenBy(d => d, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            var worldDir = topLevel ?? temp;
            var worldName = Directory.Exists(worldDir) && worldDir != temp
                ? Path.GetFileName(worldDir)
                : Path.GetFileNameWithoutExtension(zipPath);

            var dst = Path.Combine(_folder, worldName);
            if (Directory.Exists(dst)) return false;
            CopyDirectoryRecursive(worldDir, dst);
            return true;
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to install world from archive", ex);
            return false;
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception ex) { LauncherLog.Error("Failed to clean temp world import dir", ex); }
        }
    }

    private static void CopyDirectoryRecursive(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectoryRecursive(dir, Path.Combine(dest, Path.GetFileName(dir)));
    }

    public void Dispose()
    {
        try { _filterCts?.Cancel(); _filterCts?.Dispose(); } catch { }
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
        CurrentLightboxEntry = null;
        try { LightboxImage?.Dispose(); } catch { }
        LightboxImage = null;
    }
}