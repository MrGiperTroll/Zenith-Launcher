using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// File actions (toggle, bulk enable/disable, delete confirmation, locate/open,
/// world backup), screenshot lightbox viewer, and drag-and-drop/file picker import.
/// </summary>
public partial class FileListViewModel
{
    [ObservableProperty]
    private bool _isDeleteConfirmOpen;

    [ObservableProperty]
    private InstanceFileEntry? _pendingDeleteEntry;

    public string PendingDeleteName => PendingDeleteEntry?.DisplayName ?? PendingDeleteEntry?.Name ?? "";
    public string PendingDeletePrompt => string.Format(L10n.T("fl_delete_prompt"), PendingDeleteName);

    [ObservableProperty] private bool _isLightboxOpen;
    [ObservableProperty] private InstanceFileEntry? _currentLightboxEntry;
    [ObservableProperty] private Bitmap? _lightboxImage;

    [RelayCommand]
    private void ToggleFile(InstanceFileEntry entry)
    {
        if (entry == null) return;
        BeginSuppressWatcher();
        try
        {
            string currentPath = entry.FullPath;
            if (!IsDirectResolvedChildOfFolder(currentPath, _folder))
            {
                _reportError($"Refused to modify path outside '{Title}': {entry.Name}");
                return;
            }
            if (!File.Exists(currentPath) && !Directory.Exists(currentPath))
                throw new FileNotFoundException("The selected file no longer exists.", currentPath);

            bool isCurrentlyDisabled = currentPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            if (!isCurrentlyDisabled && !_supportsDisable)
                return;

            var target = isCurrentlyDisabled ? currentPath[..^9] : currentPath + ".disabled";
            if (!IsDirectResolvedChildOfFolder(target, _folder))
            {
                _reportError($"Refused to modify path outside '{Title}': {entry.Name}");
                return;
            }

            // A row owns its original path. A sibling with the opposite enabled
            // state is a different file, never an alias for the selected row.
            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException("A file or directory with the target name already exists.");

            if (Directory.Exists(currentPath)) Directory.Move(currentPath, target);
            else File.Move(currentPath, target);

            entry.FullPath = target;
            entry.Name = Path.GetFileName(target);
            entry.IsEnabled = isCurrentlyDisabled;
            ClearPendingUpdates(); // Paths in the previously checked candidates are stale.

        }
        catch (Exception ex)
        {
            _reportError(string.Format(L10n.T("fl_toggle_failed"), entry.Name, ex.Message));
            bool onDiskEnabled = !entry.FullPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            entry.IsEnabled = onDiskEnabled;
        }
        finally
        {
            EndSuppressWatcher();
        }
        ApplyFilter();
    }

    [RelayCommand]
    public void RequestDeleteFile(InstanceFileEntry? entry)
    {
        if (entry == null) return;
        PendingDeleteEntry = entry;
        OnPropertyChanged(nameof(PendingDeleteName));
        OnPropertyChanged(nameof(PendingDeletePrompt));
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

        BeginSuppressWatcher();
        try
        {
            await Task.Run(() =>
            {
                try
                {
                    if (!IsDirectResolvedChildOfFolder(entry.FullPath, _folder))
                    {
                        ReportErrorOnUi($"Refused to delete path outside '{Title}': {entry.Name}");
                        return;
                    }
                    if (Directory.Exists(entry.FullPath))
                    {
                        var isReparse = (File.GetAttributes(entry.FullPath) & FileAttributes.ReparsePoint) != 0;
                        Directory.Delete(entry.FullPath, recursive: !isReparse);
                    }
                    else if (File.Exists(entry.FullPath))
                    {
                        var instance = _updateContentType == "mod" ? _updateInstance : null;
                        var op = instance?.Operations?.Begin(PluginApi.PluginOperationKind.ModDelete, instance.Id, entry.Name, "delete");
                        if (instance != null) Services.Plugins.PluginOperations.BackupIfRequested(op, instance.Path, entry.FullPath);
                        File.Delete(entry.FullPath);
                        instance?.Operations?.Complete(op);
                    }
                }
                catch (Exception ex)
                {
                    ReportErrorOnUi($"Failed to delete {entry.Name}: {ex.Message}");
                }
            });
        }
        finally
        {
            EndSuppressWatcher();
        }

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
    public async Task ImportFilesAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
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
            if (_kind != InstanceFileKind.Screenshot || !CanOpenScreenshot(_folder, entry.FullPath))
            {
                _reportError($"File not found: {entry.FullPath}");
                return;
            }
            using var viewer = Process.Start(new ProcessStartInfo { FileName = Path.GetFullPath(entry.FullPath), UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _reportError($"Failed to open {entry.Name}: {ex.Message}");
        }
    }

    private static bool IsRevealableChild(string folder, string path) =>
        IsDirectResolvedChildOfFolder(path, folder) &&
        (File.Exists(path) || Directory.Exists(path)) &&
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    internal static bool CanOpenScreenshot(string folder, string path) =>
        IsRevealableChild(folder, path) && File.Exists(path) &&
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    internal static ProcessStartInfo? BuildRevealRequest(string folder, string path)
    {
        if (!IsRevealableChild(folder, path)) return null;
        var fullPath = Path.GetFullPath(path);
        // Never shell-open a file on a Reveal action; only Explorer receives the path.
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false
        };
        if (Directory.Exists(fullPath))
            start.ArgumentList.Add(fullPath);
        else
            start.Arguments = $"/select,\"{fullPath}\""; // Explorer expects /select,"path", not a quoted switch.
        return start;
    }

    [RelayCommand]
    private void LocateFile(InstanceFileEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.FullPath)) return;
        try
        {
            var start = BuildRevealRequest(_folder, entry.FullPath);
            if (start == null) return;
            using var explorer = Process.Start(start);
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

    private int _lightboxLoadVersion;
    internal Task LightboxLoadTask { get; private set; } = Task.CompletedTask;

    partial void OnCurrentLightboxEntryChanged(InstanceFileEntry? value)
    {
        var version = ++_lightboxLoadVersion;
        var old = LightboxImage;
        LightboxImage = null;
        try { old?.Dispose(); } catch { }

        if (_isDisposed || value == null || string.IsNullOrWhiteSpace(value.FullPath))
            return;

        LightboxLoadTask = LoadLightboxAsync(value, version);
    }

    private async Task LoadLightboxAsync(InstanceFileEntry entry, int version)
    {
        Bitmap? pending = null;
        var path = entry.FullPath;
        try
        {
            pending = await Task.Run(() =>
            {
                using var source = File.OpenRead(path);
                return Bitmap.DecodeToWidth(source, 1920, BitmapInterpolationMode.HighQuality);
            });
            if (_isDisposed || version != _lightboxLoadVersion || !ReferenceEquals(entry, CurrentLightboxEntry))
                return;

            LightboxImage = pending;
            pending = null; // Ownership transfers only to the still-current lightbox.
        }
        catch
        {
            // A missing/corrupt image must not clear a newer successful navigation result.
        }
        finally
        {
            pending?.Dispose();
        }
    }

    [RelayCommand]
    public void OpenLightbox(InstanceFileEntry? entry)
    {
        if (_isDisposed || entry == null) return;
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
    private async Task BackupFileAsync(InstanceFileEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.FullPath) || !Directory.Exists(entry.FullPath)) return;
        string? tempZip = null;
        try
        {
            if (!IsDirectResolvedChildOfFolder(entry.FullPath, _folder))
            {
                _reportError($"Refused to back up path outside '{Title}': {entry.Name}");
                return;
            }
            if ((File.GetAttributes(entry.FullPath) & FileAttributes.ReparsePoint) != 0)
            {
                _reportError($"Backup of {entry.Name} refused: directory is a symbolic link or junction.");
                return;
            }

            var parent = Directory.GetParent(_folder)?.FullName;
            if (string.IsNullOrWhiteSpace(parent))
                throw new InvalidOperationException("Cannot determine backups directory.");

            var backupRoot = Path.Combine(parent, "backups");
            Directory.CreateDirectory(backupRoot);

            var rawName = Path.GetFileName(entry.FullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var name = WindowsPathSafety.SanitizeSegment(rawName, "world");

            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var dest = Path.Combine(backupRoot, $"{name}_{stamp}.zip");
            int suffix = 1;
            while (File.Exists(dest))
            {
                dest = Path.Combine(backupRoot, $"{name}_{stamp}_{suffix}.zip");
                suffix++;
            }

            tempZip = $"{dest}.{Guid.NewGuid():N}.tmp";
            await Task.Run(() => CreateZipSkippingReparsePoints(entry.FullPath, tempZip));
            FileRetry.MoveFile(tempZip, dest, overwrite: false);
            tempZip = null;
            _reportError($"World backup created: {dest}");
        }
        catch (Exception ex)
        {
            if (tempZip != null)
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); }
                catch (Exception cleanup) { LauncherLog.Warn($"World backup temp cleanup failed: {cleanup.Message}"); }
            }
            _reportError($"Backup of {entry.Name} failed: {ex.Message}");
        }
    }

    private static bool IsDirectResolvedChildOfFolder(string? candidate, string? folder)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(folder))
            return false;
        if (!WindowsPathSafety.IsDirectChildOf(candidate, folder))
            return false;

        try
        {
            var resolvedFolder = WindowsPathSafety.ResolveFinalPathWithAncestors(folder);
            var candidateParent = Path.GetDirectoryName(WindowsPathSafety.NormalizeFullPath(candidate));
            if (string.IsNullOrEmpty(candidateParent))
                return false;

            var resolvedParent = WindowsPathSafety.ResolveFinalPathWithAncestors(candidateParent);
            return string.Equals(resolvedParent, resolvedFolder, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to verify containment for '{candidate}' under '{folder}': {ex.Message}");
            return false;
        }
    }

    private static void CreateZipSkippingReparsePoints(string sourceDir, string zipPath)
    {
        var sourceAttrs = File.GetAttributes(sourceDir);
        if ((sourceAttrs & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Cannot back up a directory that is a symbolic link or junction.");

        using var fs = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);

        var rootFull = WindowsPathSafety.NormalizeFullPath(sourceDir);
        var stack = new Stack<string>();
        stack.Push(rootFull);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var file in Directory.EnumerateFiles(current))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    continue;

                var rel = Path.GetRelativePath(rootFull, file).Replace('\\', '/');
                archive.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
            }

            foreach (var subDir in Directory.EnumerateDirectories(current))
            {
                if ((File.GetAttributes(subDir) & FileAttributes.ReparsePoint) != 0)
                    continue;

                stack.Push(subDir);
            }
        }
    }

    public void ImportPaths(IEnumerable<string> paths)
    {
        var imported = 0;
        var ignored = 0;
        var invalid = 0;
        BeginSuppressWatcher();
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

                        var folderLeaf = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        if (!WindowsPathSafety.IsSinglePathSegment(folderLeaf))
                        {
                            invalid++;
                            continue;
                        }
                        if (_worldTarget)
                        {
                            var dst = Path.Combine(_folder, folderLeaf);
                            if (WindowsPathSafety.IsDirectChildOf(dst, _folder) && !Directory.Exists(dst))
                            {
                                PublishWorld(path, dst);
                                imported++;
                            }
                            else ignored++;
                        }
                        else if (folderLeaf.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                        {
                            ignored++;
                        }
                        else
                        {
                            var dst = Path.Combine(_folder, folderLeaf);
                            if (WindowsPathSafety.IsDirectChildOf(dst, _folder) && !Directory.Exists(dst))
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

                    var fileLeaf = Path.GetFileName(path);
                    if (!WindowsPathSafety.IsSinglePathSegment(fileLeaf))
                    {
                        invalid++;
                        continue;
                    }
                    var target = Path.Combine(_folder, fileLeaf);
                    if (!WindowsPathSafety.IsDirectChildOf(target, _folder))
                    {
                        invalid++;
                        continue;
                    }
                    if (_worldTarget && ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        if (ImportWorldZip(path, out var invalidWorld)) imported++;
                        else if (invalidWorld) invalid++;
                        else ignored++;
                        continue;
                    }

                    if (File.Exists(target)) { ignored++; continue; }
                    var instance = _updateContentType == "mod" ? _updateInstance : null;
                    var op = instance == null ? null : Services.Plugins.PluginOperations.BeginMod(instance, "", Path.GetFileName(target));
                    if (op != null)
                    {
                        if (!WindowsPathSafety.IsSinglePathSegment(op.Value))
                            throw new InvalidDataException($"Plugin returned invalid file name: '{op.Value}'.");
                        target = Path.Combine(_folder, op.Value);
                        if (!WindowsPathSafety.IsDirectChildOf(target, _folder))
                            throw new InvalidDataException($"Plugin returned path escaping '{Title}': '{op.Value}'.");
                    }
                    File.Copy(path, target);
                    instance?.Operations?.Complete(op);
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
        finally
        {
            EndSuppressWatcher();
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

    internal bool ImportWorldZip(string zipPath) => ImportWorldZip(zipPath, out _);

    private bool ImportWorldZip(string zipPath, out bool invalidWorld)
    {
        invalidWorld = false;
        var temp = Path.Combine(Path.GetTempPath(), $"zenith_world_{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            ZipHelper.SafeExtractZip(zipPath, temp, overwriteFiles: true);

            string? worldDir;
            if (File.Exists(Path.Combine(temp, "level.dat")))
            {
                worldDir = temp;
            }
            else
            {
                // Allow wrapper directories but never guess between multiple worlds.
                var pending = new Stack<string>();
                pending.Push(temp);
                var candidates = new List<string>();
                while (pending.Count > 0 && candidates.Count < 2)
                {
                    foreach (var child in Directory.GetDirectories(pending.Pop()))
                    {
                        if (string.Equals(Path.GetFileName(child), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (File.Exists(Path.Combine(child, "level.dat")))
                            candidates.Add(child);
                        else
                            pending.Push(child);
                    }
                }
                worldDir = candidates.Count == 1 ? candidates[0] : null;
            }

            if (worldDir == null || !Directory.Exists(worldDir))
            {
                invalidWorld = true;
                return false;
            }

            var worldName = WindowsPathSafety.SanitizeSegment(
                worldDir != temp ? Path.GetFileName(worldDir) : Path.GetFileNameWithoutExtension(zipPath),
                "World");

            var dst = Path.Combine(_folder, worldName);
            if (!WindowsPathSafety.IsDirectChildOf(dst, _folder))
                return false;
            if (Directory.Exists(dst)) return false;
            PublishWorld(worldDir, dst);
            return true;
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to install world from archive", ex);
            throw;
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception ex) { LauncherLog.Error("Failed to clean temp world import dir", ex); }
        }
    }

    internal static void PublishWorld(string source, string destination)
    {
        var stage = Path.Combine(Directory.GetParent(destination)!.FullName, $".install-{Guid.NewGuid():N}");
        try
        {
            CopyDirectoryRecursive(source, stage);
            Directory.Move(stage, destination);
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            catch (Exception ex) { LauncherLog.Error("World staging cleanup failed", ex); }
        }
    }

    private static void CopyDirectoryRecursive(string source, string dest, bool isRoot = true)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
        {
            if (isRoot)
                throw new IOException($"Refusing to copy reparse point directory '{source}'.");
            return;
        }
        if (WindowsPathSafety.IsUnderDirectory(dest, source, allowEqual: true))
            throw new IOException($"Destination '{dest}' cannot be inside source '{source}'.");

        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(source))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                continue;
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
        }
        foreach (var dir in Directory.GetDirectories(source))
        {
            if (string.Equals(Path.GetFileName(dir), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                continue;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                continue;
            CopyDirectoryRecursive(dir, Path.Combine(dest, Path.GetFileName(dir)), isRoot: false);
        }
    }
}
