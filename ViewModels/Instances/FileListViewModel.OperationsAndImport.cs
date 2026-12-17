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
                    if (Directory.Exists(entry.FullPath)) Directory.Delete(entry.FullPath, true);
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
                    var instance = _updateContentType == "mod" ? _updateInstance : null;
                    var op = instance == null ? null : Services.Plugins.PluginOperations.BeginMod(instance, "", Path.GetFileName(target));
                    if (op != null) target = Path.Combine(_folder, op.Value);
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

    internal bool ImportWorldZip(string zipPath)
    {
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
                var candidates = Directory.GetDirectories(temp)
                    .Where(d => !string.Equals(Path.GetFileName(d), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(d => File.Exists(Path.Combine(d, "level.dat")))
                    .ThenBy(d => d, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                worldDir = candidates.FirstOrDefault(d => File.Exists(Path.Combine(d, "level.dat")))
                    ?? candidates.FirstOrDefault();
            }

            if (worldDir == null || !Directory.Exists(worldDir))
                return false;

            var worldName = worldDir != temp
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
        {
            if (string.Equals(Path.GetFileName(dir), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                continue;
            CopyDirectoryRecursive(dir, Path.Combine(dest, Path.GetFileName(dir)));
        }
    }
}
