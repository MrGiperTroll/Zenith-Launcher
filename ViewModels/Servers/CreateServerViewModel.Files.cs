using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Sandboxed server file explorer (chroot-guarded browsing, sorting, uploads,
/// rename/delete/new items) and encoding-preserving in-app text editor.
/// </summary>
public partial class CreateServerViewModel
{
    // In-App File Editor State
    [ObservableProperty] private bool _isFileEditorOpen;
    [ObservableProperty] private string _editingFileName = "";
    [ObservableProperty] private string _editingFileFullPath = "";
    [ObservableProperty] private string _editingFileContent = "";
    [ObservableProperty] private string _fileEditorStatusMessage = "";
    [ObservableProperty] private bool _isFileEditorSaving;
    private System.Text.Encoding? _editingFileEncoding;

    // File Manager State
    public ObservableCollection<ServerFileItem> ServerFiles { get; } = new();
    [ObservableProperty] private string _currentBrowsePath = "";
    [ObservableProperty] private string _currentBrowseRelativePath = "/";
    [ObservableProperty] private bool _canNavigateUp;
    [ObservableProperty] private bool _isFilesEmpty;
    [ObservableProperty] private string _fileOperationStatus = "";

    // File table sorting (clickable column headers).
    [ObservableProperty] private string _fileSortColumn = "Name";
    [ObservableProperty] private bool _fileSortDescending;
    private const string SortChevronUp = "M7.41 15.41L12 10.83l4.59 4.58L18 14l-6-6-6 6z";
    private const string SortChevronDown = "M7.41 8.59L12 13.17l4.59-4.58L18 10l-6 6-6-6 1.41-1.41z";
    public string? FileSortNameIcon => FileSortColumn != "Name" ? null : (FileSortDescending ? SortChevronDown : SortChevronUp);
    public string? FileSortDateIcon => FileSortColumn != "Date" ? null : (FileSortDescending ? SortChevronDown : SortChevronUp);
    public string? FileSortSizeIcon => FileSortColumn != "Size" ? null : (FileSortDescending ? SortChevronDown : SortChevronUp);

    [ObservableProperty] private bool _isRenamingFile;
    [ObservableProperty] private string _renamingFileNewName = "";
    private ServerFileItem? _renamingFileItem;

    // File listing cancellation (overlapping refreshes) and path isolation root guard.
    private CancellationTokenSource? _filesCts;

    private static readonly HashSet<string> ReservedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".properties", ".json", ".txt", ".yml", ".yaml", ".log",
        ".bat", ".sh", ".cmd", ".toml", ".cfg", ".ini", ".conf",
        ".xml", ".md", ".env", ".csv", ".mcmeta"
    };

    [RelayCommand]
    public void SortFilesBy(string? column)
    {
        if (string.IsNullOrWhiteSpace(column)) return;
        if (string.Equals(FileSortColumn, column, StringComparison.OrdinalIgnoreCase))
            FileSortDescending = !FileSortDescending;
        else
        {
            FileSortColumn = column;
            FileSortDescending = false;
        }
        OnPropertyChanged(nameof(FileSortNameIcon));
        OnPropertyChanged(nameof(FileSortDateIcon));
        OnPropertyChanged(nameof(FileSortSizeIcon));
        _ = RefreshFilesAsync();
    }

    private IEnumerable<ServerFileItem> ApplyFileSort(List<ServerFileItem> items)
    {
        var ordered = items.OrderByDescending(x => x.IsDirectory);
        return FileSortColumn switch
        {
            "Date" => FileSortDescending
                ? ordered.ThenByDescending(x => x.ModifiedDisplay).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                : ordered.ThenBy(x => x.ModifiedDisplay).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            "Size" => FileSortDescending
                ? ordered.ThenByDescending(x => x.SizeBytes).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                : ordered.ThenBy(x => x.SizeBytes).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            _ => FileSortDescending
                ? ordered.ThenByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase)
                : ordered.ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>Chroot guard: true only if path resolves inside the server folder.</summary>
    public static bool IsPathInsideRoot(string root, string? path)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (p.Equals(r, StringComparison.OrdinalIgnoreCase)) return true;
            var rel = Path.GetRelativePath(r, p);
            return !rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel);
        }
        catch { return false; }
    }

    private bool IsInActiveServer(string? path) => IsPathInsideRoot(ActiveServerDirectory, path);

    private static bool IsSafeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var t = name.Trim();
        if (t.Length == 0 || t.Length > 255) return false;
        if (t == "." || t == ".." || t.StartsWith("..", StringComparison.Ordinal)) return false;
        if (t.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (t.Contains('/') || t.Contains('\\')) return false;
        // Windows silently mangles these: "file " == "file", "con.txt" is a device.
        if (t.EndsWith('.') || t.EndsWith(' ')) return false;
        var stem = t.Split('.')[0];
        if (ReservedFileNames.Contains(stem)) return false;
        return true;
    }

    [RelayCommand]
    public async Task RefreshFilesAsync()
    {
        _filesCts?.Cancel();
        try { _filesCts?.Dispose(); } catch { }
        _filesCts = new CancellationTokenSource();
        var ct = _filesCts.Token;

        if (string.IsNullOrWhiteSpace(ActiveServerDirectory) || !Directory.Exists(ActiveServerDirectory))
        {
            ServerFiles.Clear();
            IsFilesEmpty = true;
            return;
        }

        // Chroot: never browse outside the server folder (resolves ".." and symlinks).
        if (string.IsNullOrWhiteSpace(CurrentBrowsePath) || !Directory.Exists(CurrentBrowsePath) ||
            !IsInActiveServer(CurrentBrowsePath))
        {
            CurrentBrowsePath = ActiveServerDirectory;
        }

        try
        {
            var browsePath = CurrentBrowsePath;
            var activeFull = Path.GetFullPath(ActiveServerDirectory).TrimEnd('\\', '/');
            var currFull = Path.GetFullPath(browsePath).TrimEnd('\\', '/');
            var canUp = !string.Equals(activeFull, currFull, StringComparison.OrdinalIgnoreCase);
            var rel = Path.GetRelativePath(activeFull, currFull);
            var relDisplay = string.IsNullOrWhiteSpace(rel) || rel == "." ? "/" : "/" + rel.Replace('\\', '/');

            var items = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var result = new List<ServerFileItem>();

                var dirs = Directory.GetDirectories(browsePath);
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                foreach (var d in dirs)
                {
                    ct.ThrowIfCancellationRequested();
                    var dirInfo = new DirectoryInfo(d);
                    result.Add(new ServerFileItem
                    {
                        Name = dirInfo.Name,
                        FullPath = d,
                        IsDirectory = true,
                        SizeBytes = 0,
                        SizeDisplay = "--",
                        ModifiedDisplay = dirInfo.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        IconKind = "folder",
                        IconData = "M10 4H4c-1.1 0-1.99.9-1.99 2L2 18c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2h-8l-2-2z",
                        IconColor = "#60A5FA"
                    });
                }

                var files = Directory.GetFiles(browsePath);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (var f in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var fi = new FileInfo(f);
                    var ext = fi.Extension.ToLowerInvariant();
                    string iconData;
                    string iconColor;
                    string iconKind;

                    if (ext is ".properties" or ".yml" or ".yaml" or ".json" or ".toml" or ".txt")
                    {
                        iconKind = "config";
                        iconData = "M14 2H6c-1.1 0-1.99.9-1.99 2L4 20c0 1.1.89 2 1.99 2H18c1.1 0 2-.9 2-2V8l-6-6zm2 16H8v-2h8v2zm0-4H8v-2h8v2zm-3-5V3.5L18.5 9H13z";
                        iconColor = "#FBBF24";
                    }
                    else if (ext is ".jar" or ".bat" or ".sh" or ".cmd")
                    {
                        iconKind = "package";
                        iconData = "M12 2l-8 4.5v9L12 20l8-4.5v-9L12 2zm0 2.2l5.7 3.2L12 10.6 6.3 7.4 12 4.2z";
                        iconColor = "#34D399";
                    }
                    else if (ext is ".log" or ".gz")
                    {
                        iconKind = "log";
                        iconData = "M19 3H5c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-2 10H7v-2h10v2zm0-4H7V7h10v2z";
                        iconColor = "#A78BFA";
                    }
                    else
                    {
                        iconKind = "file";
                        iconData = "M14 2H6c-1.1 0-1.99.9-1.99 2L4 20c0 1.1.89 2 1.99 2H18c1.1 0 2-.9 2-2V8l-6-6zm4 18H6V4h7v5h5v11z";
                        iconColor = "#9CA3AF";
                    }

                    result.Add(new ServerFileItem
                    {
                        Name = fi.Name,
                        FullPath = f,
                        IsDirectory = false,
                        SizeBytes = fi.Length,
                        SizeDisplay = FormatFileSize(fi.Length),
                        ModifiedDisplay = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        IconKind = iconKind,
                        IconData = iconData,
                        IconColor = iconColor
                    });
                }
                return result;
            }, ct);

            if (ct.IsCancellationRequested) return;
            CanNavigateUp = canUp;
            CurrentBrowseRelativePath = relDisplay;
            ServerFiles.Clear();
            foreach (var it in ApplyFileSort(items)) ServerFiles.Add(it);
            IsFilesEmpty = ServerFiles.Count == 0;
            FileOperationStatus = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            LauncherLog.Error("Failed to refresh server files", ex);
            FileOperationStatus = ex.Message;
        }
    }

    public void RefreshFiles() => _ = RefreshFilesAsync();

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    [RelayCommand]
    public void NavigateUpDirectory()
    {
        if (!CanNavigateUp) return;
        try
        {
            var parent = Directory.GetParent(CurrentBrowsePath)?.FullName;
            if (parent != null && IsInActiveServer(parent))
            {
                CurrentBrowsePath = parent;
                _ = RefreshFilesAsync();
            }
        }
        catch { }
    }

    [RelayCommand]
    public async Task NavigateIntoFileItem(ServerFileItem? item)
    {
        if (item == null || !IsInActiveServer(item.FullPath)) return;
        if (item.IsDirectory)
        {
            CurrentBrowsePath = item.FullPath;
            await RefreshFilesAsync();
        }
        else
        {
            await OpenFileItem(item);
        }
    }

    [RelayCommand]
    public async Task OpenFileItem(ServerFileItem? item)
    {
        if (item == null || !IsInActiveServer(item.FullPath)) return;
        try
        {
            if (item.IsDirectory)
            {
                CurrentBrowsePath = item.FullPath;
                await RefreshFilesAsync();
            }
            else if (File.Exists(item.FullPath))
            {
                var ext = Path.GetExtension(item.FullPath);
                if (TextExtensions.Contains(ext))
                {
                    var info = new FileInfo(item.FullPath);
                    if (info.Length > 2 * 1024 * 1024)
                    {
                        FileOperationStatus = L10n.T("cs_file_too_large");
                        return;
                    }
                    EditingFileName = Path.GetFileName(item.FullPath);
                    EditingFileFullPath = item.FullPath;
                    var (text, enc) = await ReadTextPreservingEncodingAsync(item.FullPath);
                    EditingFileContent = text;
                    _editingFileEncoding = enc;
                    FileEditorStatusMessage = "";
                    IsFileEditorOpen = true;
                }
                else
                {
                    Process.Start(new ProcessStartInfo { FileName = item.FullPath, UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to open file {item.FullPath}", ex);
            FileOperationStatus = string.Format(L10n.T("cs_open_error"), ex.Message);
        }
    }

    [RelayCommand]
    public async Task SaveEditedFileAsync()
    {
        if (string.IsNullOrWhiteSpace(EditingFileFullPath) || !IsInActiveServer(EditingFileFullPath)) return;
        try
        {
            IsFileEditorSaving = true;
            await WriteTextPreservingEncodingAsync(EditingFileFullPath, EditingFileContent ?? "", _editingFileEncoding);
            FileEditorStatusMessage = L10n.T("cs_editor_saved");
            await RefreshFilesAsync();
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to save file {EditingFileFullPath}", ex);
            FileEditorStatusMessage = string.Format(L10n.T("cs_save_error"), ex.Message);
        }
        finally
        {
            IsFileEditorSaving = false;
        }
    }

    [RelayCommand]
    public void CloseFileEditor()
    {
        IsFileEditorOpen = false;
        EditingFileName = "";
        EditingFileFullPath = "";
        EditingFileContent = "";
        FileEditorStatusMessage = "";
        _editingFileEncoding = null;
    }

    /// <summary>Reads text while remembering BOM/encoding so save doesn't rewrite bytes.</summary>
    private static async Task<(string Text, System.Text.Encoding? Encoding)> ReadTextPreservingEncodingAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), new System.Text.UTF8Encoding(true));
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (System.Text.Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), System.Text.Encoding.Unicode);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (System.Text.Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), System.Text.Encoding.BigEndianUnicode);
        return (System.Text.Encoding.UTF8.GetString(bytes), null);
    }

    private static Task WriteTextPreservingEncodingAsync(string path, string content, System.Text.Encoding? enc) =>
        File.WriteAllTextAsync(path, content, enc ?? new System.Text.UTF8Encoding(false));

    [RelayCommand]
    public void StartRenameFile(ServerFileItem? item)
    {
        if (item == null) return;
        _renamingFileItem = item;
        RenamingFileNewName = item.Name;
        IsRenamingFile = true;
    }

    [RelayCommand]
    public void CancelRenameFile()
    {
        IsRenamingFile = false;
        _renamingFileItem = null;
    }

    [RelayCommand]
    public async Task ConfirmRenameFile()
    {
        if (_renamingFileItem == null || !IsSafeFileName(RenamingFileNewName)) return;
        if (!IsInActiveServer(_renamingFileItem.FullPath)) return;
        try
        {
            var newPath = Path.Combine(CurrentBrowsePath, RenamingFileNewName.Trim());
            if (!IsInActiveServer(newPath)) return;
            if (newPath == _renamingFileItem.FullPath) { CancelRenameFile(); return; }
            if (File.Exists(newPath) || Directory.Exists(newPath))
            {
                FileOperationStatus = L10n.T("cs_file_exists");
                return;
            }
            if (_renamingFileItem.IsDirectory)
                FileRetry.MoveDirectory(_renamingFileItem.FullPath, newPath);
            else
                FileRetry.MoveFile(_renamingFileItem.FullPath, newPath);

            CancelRenameFile();
            await RefreshFilesAsync();
        }
        catch (Exception ex)
        {
            FileOperationStatus = string.Format(L10n.T("cs_rename_error"), ex.Message);
        }
    }

    [RelayCommand]
    public async Task CreateNewFolder()
    {
        if (string.IsNullOrWhiteSpace(CurrentBrowsePath) || !IsInActiveServer(CurrentBrowsePath)) return;
        try
        {
            string baseName = "New Folder";
            string name = baseName;
            int counter = 1;
            while (Directory.Exists(Path.Combine(CurrentBrowsePath, name)) || File.Exists(Path.Combine(CurrentBrowsePath, name)))
            {
                name = $"{baseName} ({counter++})";
            }
            Directory.CreateDirectory(Path.Combine(CurrentBrowsePath, name));
            await RefreshFilesAsync();
            var item = ServerFiles.FirstOrDefault(f => f.Name == name);
            if (item != null) StartRenameFile(item);
        }
        catch { }
    }

    [RelayCommand]
    public async Task CreateNewFile()
    {
        if (string.IsNullOrWhiteSpace(CurrentBrowsePath) || !IsInActiveServer(CurrentBrowsePath)) return;
        try
        {
            string baseName = "new_file";
            string ext = ".txt";
            string name = baseName + ext;
            int counter = 1;
            while (Directory.Exists(Path.Combine(CurrentBrowsePath, name)) || File.Exists(Path.Combine(CurrentBrowsePath, name)))
            {
                name = $"{baseName}_{counter++}{ext}";
            }
            File.WriteAllText(Path.Combine(CurrentBrowsePath, name), "");
            await RefreshFilesAsync();
            var item = ServerFiles.FirstOrDefault(f => f.Name == name);
            if (item != null) StartRenameFile(item);
        }
        catch { }
    }

    [RelayCommand]
    public async Task DeleteFileItem(ServerFileItem? item)
    {
        if (item == null || !IsInActiveServer(item.FullPath)) return;
        // Never allow deleting the server root itself.
        try
        {
            var rootFull = Path.GetFullPath(ActiveServerDirectory).TrimEnd('\\', '/');
            var targetFull = Path.GetFullPath(item.FullPath).TrimEnd('\\', '/');
            if (string.Equals(rootFull, targetFull, StringComparison.OrdinalIgnoreCase)) return;
            if (item.IsDirectory && Directory.Exists(item.FullPath))
            {
                await Task.Run(() => FileRetry.DeleteDirectory(item.FullPath, true));
            }
            else if (File.Exists(item.FullPath))
            {
                FileRetry.DeleteFile(item.FullPath);
            }
            await RefreshFilesAsync();
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to delete {item.FullPath}", ex);
            FileOperationStatus = string.Format(L10n.T("cs_delete_error"), ex.Message);
        }
    }

    [RelayCommand]
    public async Task UploadServerFilesAsync()
    {
        if (string.IsNullOrWhiteSpace(CurrentBrowsePath) || !Directory.Exists(CurrentBrowsePath))
            return;
        if (!IsInActiveServer(CurrentBrowsePath)) return;

        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("cs_file_upload"),
            AllowMultiple = true
        });

        if (files == null || files.Count == 0) return;

        try
        {
            foreach (var f in files)
            {
                var local = f.Path.LocalPath;
                if (!string.IsNullOrEmpty(local) && File.Exists(local))
                {
                    var dest = Path.Combine(CurrentBrowsePath, Path.GetFileName(local));
                    if (!IsInActiveServer(dest)) continue;
                    File.Copy(local, dest, true);
                }
            }
            await RefreshFilesAsync();
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to upload file(s)", ex);
            FileOperationStatus = string.Format(L10n.T("cs_upload_error"), ex.Message);
        }
    }

    [RelayCommand]
    public void OpenCurrentFolderInExplorer()
    {
        var target = !string.IsNullOrWhiteSpace(CurrentBrowsePath) && Directory.Exists(CurrentBrowsePath)
            ? CurrentBrowsePath
            : (!string.IsNullOrWhiteSpace(CurrentBrowsePath) ? CurrentBrowsePath : ActiveServerDirectory);
        if (string.IsNullOrWhiteSpace(target)) return;
        try
        {
            FolderOpener.EnsureAndOpen(target);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to open current folder in explorer", ex);
        }
    }
}
