using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Server world management (level.dat metadata, datapacks, backup export,
/// zip-bomb-safe world import, live world settings, and countdown-guarded reset).
/// </summary>
public partial class CreateServerViewModel
{
    [ObservableProperty] private bool _showWorldResetConfirm;
    [ObservableProperty] private string _worldResetStatusMessage = "";

    // World Management state (Tab 7)
    [ObservableProperty] private bool _hasWorldIcon;
    [ObservableProperty] private Bitmap? _worldIconBitmap;
    [ObservableProperty] private string _worldNameDisplay = "world";
    [ObservableProperty] private string _worldSizeDisplay = "0 MB";
    [ObservableProperty] private bool _isWorldSettingsOpen;
    [ObservableProperty] private string _worldStatusMessage = "";
    [ObservableProperty] private string _worldDifficulty = "normal";
    [ObservableProperty] private bool _worldHardcore;
    [ObservableProperty] private bool _worldGenerateStructures = true;
    public ObservableCollection<string> EnabledDatapacks { get; } = new();
    public ObservableCollection<string> DisabledDatapacks { get; } = new();

    // Reset World 5-Second Countdown Timer
    [ObservableProperty] private bool _isResetCountdownActive;
    [ObservableProperty] private int _resetCountdownSeconds = 5;
    [ObservableProperty] private string _resetButtonText = "";
    [ObservableProperty] private bool _canConfirmResetWorld;
    private DispatcherTimer? _resetCountdownTimer;

    private void ResetWorldConfirmationState()
    {
        WorldResetStatusMessage = "";
        ShowWorldResetConfirm = false;
        IsResetCountdownActive = false;
        CanConfirmResetWorld = false;
        try
        {
            if (_resetCountdownTimer != null)
            {
                _resetCountdownTimer.Stop();
                _resetCountdownTimer.Tick -= OnResetCountdownTick;
            }
        }
        catch { }
    }

    // World Reset & Danger Actions (Tab 3: Settings)
    [RelayCommand]
    public void RequestResetWorld()
    {
        ShowWorldResetConfirm = true;
        IsResetCountdownActive = true;
        CanConfirmResetWorld = false;
        ResetCountdownSeconds = 5;
        ResetButtonText = string.Format(L10n.T("cs_reset_world_sure"), 5);
        WorldResetStatusMessage = "";

        if (_resetCountdownTimer == null)
        {
            _resetCountdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _resetCountdownTimer.Tick += OnResetCountdownTick;
        }
        else
        {
            _resetCountdownTimer.Stop();
        }
        _resetCountdownTimer.Start();
    }

    private void OnResetCountdownTick(object? sender, EventArgs e)
    {
        ResetCountdownSeconds--;
        if (ResetCountdownSeconds > 0)
        {
            ResetButtonText = string.Format(L10n.T("cs_reset_world_sure"), ResetCountdownSeconds);
        }
        else
        {
            _resetCountdownTimer?.Stop();
            IsResetCountdownActive = false;
            CanConfirmResetWorld = true;
            ResetButtonText = L10n.T("cs_reset_world_confirm");
        }
    }

    [RelayCommand]
    public void CancelResetWorld()
    {
        _resetCountdownTimer?.Stop();
        ShowWorldResetConfirm = false;
        IsResetCountdownActive = false;
        CanConfirmResetWorld = false;
    }

    [RelayCommand]
    public void ConfirmResetWorld()
    {
        if (!CanConfirmResetWorld || string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;

        try
        {
            _resetCountdownTimer?.Stop();
            ServerCreatorService.ResetWorld(ActiveServerDirectory, PropsLevelName);
            ShowWorldResetConfirm = false;
            IsResetCountdownActive = false;
            CanConfirmResetWorld = false;
            WorldResetStatusMessage = string.Format(L10n.T("cs_world_reset_done"), PropsLevelName);
        }
        catch (Exception ex)
        {
            WorldResetStatusMessage = string.Format(L10n.T("cs_world_reset_failed"), ex.Message);
        }
    }

    [RelayCommand]
    public void OpenWorldFolder()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;
        var worldDir = Path.Combine(ActiveServerDirectory, string.IsNullOrWhiteSpace(PropsLevelName) ? "world" : PropsLevelName);
        try
        {
            FolderOpener.EnsureAndOpen(worldDir);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to open world folder", ex);
        }
    }

    // --- World Management ---
    public async Task RefreshWorldInfoAsync()
    {
        var dir = ActiveServerDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

        WorldNameDisplay = !string.IsNullOrWhiteSpace(PropsLevelName) ? PropsLevelName : "world";
        WorldDifficulty = PropsDifficulty;
        WorldHardcore = PropsHardcore;
        WorldGenerateStructures = PropsGenerateStructures;

        var worldDir = Path.Combine(dir, WorldNameDisplay);
        if (!Directory.Exists(worldDir))
        {
            WorldIconBitmap?.Dispose();
            WorldIconBitmap = null;
            HasWorldIcon = false;
            WorldSizeDisplay = "Not generated yet";
            EnabledDatapacks.Clear();
            DisabledDatapacks.Clear();
            return;
        }

        // Real world data wins over server.properties: level.dat holds what the
        // world actually runs with (mode, difficulty, hardcore).
        await Task.Run(() => ApplyLevelDatInfo(worldDir));

        // Heavy disk work (recursive size + datapack scan) off the UI thread.
        // The world icon is the real icon.png from the world save folder.
        var snapshot = await Task.Run(() =>
        {
            byte[]? iconBytes = null;
            try
            {
                var iconPath = Path.Combine(worldDir, "icon.png");
                if (File.Exists(iconPath))
                    iconBytes = File.ReadAllBytes(iconPath);
            }
            catch { }

            string sizeDisplay;
            try
            {
                long totalBytes = Directory.GetFiles(worldDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                sizeDisplay = totalBytes > 1024L * 1024 * 1024
                    ? $"{(totalBytes / (1024.0 * 1024 * 1024)):F2} GB"
                    : $"{(totalBytes / (1024.0 * 1024)):F1} MB";
            }
            catch { sizeDisplay = "Unknown"; }

            var enabled = new List<string>();
            var disabled = new List<string>();
            try
            {
                var dpDir = Path.Combine(worldDir, "datapacks");
                if (Directory.Exists(dpDir))
                {
                    foreach (var file in Directory.GetFiles(dpDir, "*.zip"))
                    {
                        if (file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                            disabled.Add(Path.GetFileName(file));
                        else
                            enabled.Add(Path.GetFileName(file));
                    }
                    foreach (var d in Directory.GetDirectories(dpDir))
                    {
                        if (d.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                            disabled.Add(Path.GetFileName(d));
                        else
                            enabled.Add(Path.GetFileName(d));
                    }
                }
            }
            catch { }
            return (iconBytes, sizeDisplay, enabled, disabled);
        });

        WorldIconBitmap?.Dispose();
        WorldIconBitmap = null;
        HasWorldIcon = false;
        if (snapshot.iconBytes != null)
        {
            try
            {
                using var ms = new MemoryStream(snapshot.iconBytes);
                WorldIconBitmap = Bitmap.DecodeToWidth(ms, 96, BitmapInterpolationMode.MediumQuality);
                HasWorldIcon = true;
            }
            catch { }
        }
        WorldSizeDisplay = snapshot.sizeDisplay;
        EnabledDatapacks.Clear();
        DisabledDatapacks.Clear();
        foreach (var e in snapshot.enabled) EnabledDatapacks.Add(e);
        foreach (var d in snapshot.disabled) DisabledDatapacks.Add(d);
    }

    public void RefreshWorldInfo() => _ = RefreshWorldInfoAsync();

    /// <summary>
    /// Reads the world's real settings from level.dat (Data compound).
    /// Runs on a background thread; falls back to server.properties silently.
    /// </summary>
    private void ApplyLevelDatInfo(string worldDir)
    {
        try
        {
            var levelDat = Path.Combine(worldDir, "level.dat");
            if (!File.Exists(levelDat)) return;
            var root = ServersDatService.ReadNbtFile(levelDat);
            if (root == null || !root.TryGetValue("Data", out var dataObj) ||
                dataObj is not Dictionary<string, object?> data)
                return;

            if (data.TryGetValue("Difficulty", out var diff))
            {
                var diffName = diff switch
                {
                    byte b => b,
                    int i => i,
                    short s => (int)s,
                    _ => -1
                } switch
                {
                    0 => "peaceful",
                    1 => "easy",
                    2 => "normal",
                    3 => "hard",
                    _ => null
                };
                if (diffName != null)
                    Dispatcher.UIThread.Post(() => WorldDifficulty = diffName);
            }
            if (data.TryGetValue("hardcore", out var hc))
            {
                bool isHc = hc is byte hb ? hb != 0 : hc is int hi && hi != 0;
                Dispatcher.UIThread.Post(() => WorldHardcore = isHc);
            }
        }
        catch { }
    }

    [RelayCommand]
    public async Task DownloadWorldAsync()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;
        if (IsServerRunning)
        {
            WorldStatusMessage = L10n.T("cs_stop_before_backup");
            return;
        }
        var worldDir = Path.Combine(ActiveServerDirectory, WorldNameDisplay);
        if (!IsInActiveServer(worldDir) || !Directory.Exists(worldDir))
        {
            WorldStatusMessage = L10n.T("cs_world_not_exist");
            return;
        }

        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop ? desktop.MainWindow : null;
        if (topLevel?.StorageProvider == null) return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L10n.T("cs_save_world_backup"),
            DefaultExtension = "zip",
            SuggestedFileName = $"{WorldNameDisplay}-backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip"
        });

        if (file != null)
        {
            try
            {
                WorldStatusMessage = L10n.T("cs_compressing_world");
                var destZip = file.Path.LocalPath;
                if (File.Exists(destZip)) File.Delete(destZip);
                await Task.Run(() => ZipFile.CreateFromDirectory(worldDir, destZip));
                WorldStatusMessage = string.Format(L10n.T("cs_world_saved_to"), Path.GetFileName(destZip));
            }
            catch (Exception ex)
            {
                WorldStatusMessage = string.Format(L10n.T("cs_world_export_failed"), ex.Message);
            }
        }
    }

    [RelayCommand]
    public async Task UploadWorldAsync()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;
        if (IsServerRunning)
        {
            WorldStatusMessage = L10n.T("cs_stop_before_upload");
            return;
        }

        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop ? desktop.MainWindow : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("cs_select_world_zip"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(L10n.T("ft_zip_archive")) { Patterns = new[] { "*.zip" } }
            }
        });

        if (files.Count > 0)
        {
            try
            {
                WorldStatusMessage = L10n.T("cs_importing_world");
                var srcZip = files[0].Path.LocalPath;
                var worldDir = Path.Combine(ActiveServerDirectory, WorldNameDisplay);
                if (!IsInActiveServer(worldDir))
                {
                    WorldStatusMessage = L10n.T("cs_invalid_world_loc");
                    return;
                }
                var looksLikeWorld = await Task.Run(() => ZipLooksLikeWorld(srcZip));
                if (!looksLikeWorld)
                {
                    WorldStatusMessage = L10n.T("cs_bad_world_zip");
                    return;
                }
                // Extract into a staging folder first: a corrupt archive must
                // not leave a half-replaced world behind. Declared sizes are
                // capped so a zip bomb cannot fill the disk (archive ceiling).
                var stagingDir = worldDir + ".tmp-import";
                try
                {
                    if (Directory.Exists(stagingDir))
                        FileRetry.DeleteDirectory(stagingDir, true);
                    Directory.CreateDirectory(stagingDir);
                    await Task.Run(() => ExtractZipCapped(srcZip, stagingDir, 32L * 1024 * 1024 * 1024));
                    // Flatten a single top-level folder (world zips often wrap it).
                    var entries = Directory.GetFileSystemEntries(stagingDir);
                    if (entries.Length == 1 && Directory.Exists(entries[0]) &&
                        File.Exists(Path.Combine(entries[0], "level.dat")))
                    {
                        var single = entries[0];
                        var flattened = worldDir + ".tmp-flat";
                        if (Directory.Exists(flattened))
                            FileRetry.DeleteDirectory(flattened, true);
                        Directory.CreateDirectory(flattened);
                        foreach (var e in Directory.GetFileSystemEntries(single))
                        {
                            var dest = Path.Combine(flattened, Path.GetFileName(e));
                            if (Directory.Exists(e))
                                Directory.Move(e, dest);
                            else
                                File.Move(e, dest, true);
                        }
                        FileRetry.DeleteDirectory(stagingDir, true);
                        stagingDir = flattened;
                    }
                    if (!File.Exists(Path.Combine(stagingDir, "level.dat")))
                    {
                        WorldStatusMessage = L10n.T("cs_bad_world_zip");
                        return;
                    }
                    if (Directory.Exists(worldDir))
                        FileRetry.DeleteDirectory(worldDir, true);
                    FileRetry.MoveDirectory(stagingDir, worldDir);
                }
                finally
                {
                    try
                    {
                        if (Directory.Exists(stagingDir) && !string.Equals(stagingDir, worldDir, StringComparison.OrdinalIgnoreCase))
                            FileRetry.DeleteDirectory(stagingDir, true);
                        var flat = worldDir + ".tmp-flat";
                        if (Directory.Exists(flat))
                            FileRetry.DeleteDirectory(flat, true);
                    }
                    catch { }
                }
                await RefreshWorldInfoAsync();
                WorldStatusMessage = L10n.T("cs_world_uploaded_ok");
            }
            catch (Exception ex)
            {
                WorldStatusMessage = string.Format(L10n.T("cs_world_upload_failed"), ex.Message);
            }
        }
    }

    [RelayCommand]
    public void ToggleWorldSettings()
    {
        IsWorldSettingsOpen = !IsWorldSettingsOpen;
    }

    /// <summary>
    /// Extracts a zip with a declared-size ceiling and per-entry caps, so a
    /// zip bomb cannot fill the disk. Throws on violation or corruption.
    /// </summary>
    private static void ExtractZipCapped(string zipPath, string destDir, long ceilingBytes)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        long declared = 0;
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue; // directory
            declared = checked(declared + entry.Length);
            if (declared > ceilingBytes)
                throw new InvalidDataException("Archive unpacks to more than the allowed limit.");
        }
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var outPath = Path.GetFullPath(Path.Combine(destDir, rel));
            if (!outPath.StartsWith(Path.GetFullPath(destDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(outPath, Path.GetFullPath(destDir), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe archive entry: {entry.FullName}");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            using var src = entry.Open();
            using var dst = File.Create(outPath);
            var remaining = entry.Length;
            var buf = new byte[81920];
            int read;
            while ((read = src.Read(buf, 0, (int)Math.Min(buf.Length, remaining))) > 0)
            {
                dst.Write(buf, 0, read);
                remaining -= read;
            }
            if (remaining != 0)
                throw new InvalidDataException($"Truncated archive entry: {entry.FullName}");
        }
    }

    /// <summary>True if the zip contains level.dat at the root or one folder deep.</summary>
    private static bool ZipLooksLikeWorld(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/').Trim('/');
                if (name.Equals("level.dat", StringComparison.OrdinalIgnoreCase))
                    return true;
                var parts = name.Split('/');
                if (parts.Length == 2 && parts[1].Equals("level.dat", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        catch { return false; }
    }

    [RelayCommand]
    public void SaveWorldSettings()
    {
        // world-name / world-type / world-seed are not edited here by design:
        // only live world rules are persisted.
        PropsDifficulty = WorldDifficulty;
        PropsHardcore = WorldHardcore;
        PropsGenerateStructures = WorldGenerateStructures;

        if (!string.IsNullOrWhiteSpace(ActiveServerDirectory) && Directory.Exists(ActiveServerDirectory))
        {
            var dict = new Dictionary<string, string>
            {
                ["difficulty"] = PropsDifficulty,
                ["hardcore"] = PropsHardcore ? "true" : "false",
                ["generate-structures"] = PropsGenerateStructures ? "true" : "false"
            };
            ServerCreatorService.SaveProperties(ActiveServerDirectory, dict);
        }

        WorldStatusMessage = L10n.T("cs_world_settings_saved");
        IsWorldSettingsOpen = false;
    }
}
