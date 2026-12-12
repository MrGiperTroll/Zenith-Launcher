using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Per-instance Worlds, Data Packs, and servers.dat management
/// including server ping enrichment and quick-play launches.
/// </summary>
public partial class EditInstanceViewModel
{
    public ObservableCollection<InstanceFileEntry> Servers { get; } = new();

    // Data Packs (per-world)
    public ObservableCollection<string> AvailableWorlds { get; } = new();
    public ObservableCollection<InstanceFileEntry> AvailableWorldEntries { get; } = new();
    public ObservableCollection<InstanceFileEntry> DataPacks { get; } = new();

    public bool HasNoWorlds => AvailableWorldEntries.Count == 0;
    public bool HasNoSelectedWorld => AvailableWorldEntries.Count > 0 && string.IsNullOrWhiteSpace(SelectedWorld);
    public bool HasEmptyDataPacks => !string.IsNullOrWhiteSpace(SelectedWorld) && DataPacks.Count == 0;
    public bool HasDataPacks => !string.IsNullOrWhiteSpace(SelectedWorld) && DataPacks.Count > 0;

    private void NotifyDataPackStates()
    {
        OnPropertyChanged(nameof(HasNoWorlds));
        OnPropertyChanged(nameof(HasNoSelectedWorld));
        OnPropertyChanged(nameof(HasEmptyDataPacks));
        OnPropertyChanged(nameof(HasDataPacks));
    }

    [ObservableProperty]
    private string _selectedWorld = "";

    [ObservableProperty]
    private InstanceFileEntry? _selectedWorldEntry;

    partial void OnSelectedWorldChanged(string value)
    {
        var matching = AvailableWorldEntries.FirstOrDefault(w => string.Equals(w.Name, value, StringComparison.OrdinalIgnoreCase));
        if (!ReferenceEquals(SelectedWorldEntry, matching))
            SelectedWorldEntry = matching;
        RefreshDataPacks();
        NotifyDataPackStates();
        UpdateActiveContentWatchers();
    }

    partial void OnSelectedWorldEntryChanged(InstanceFileEntry? value)
    {
        var nextFolder = value?.Name ?? "";
        if (!string.Equals(SelectedWorld, nextFolder, StringComparison.Ordinal))
            SelectedWorld = nextFolder;
    }

    [RelayCommand]
    private void SelectWorld(string? world)
    {
        if (!string.IsNullOrWhiteSpace(world))
            SelectedWorld = world;
    }

    [RelayCommand]
    private void SelectWorldEntry(InstanceFileEntry? entry)
    {
        if (entry != null)
            SelectedWorld = entry.Name;
    }

    private void RefreshAvailableWorlds()
    {
        var saves = Path.Combine(Instance.Path, "saves");
        var worldEntries = new List<InstanceFileEntry>();
        if (Directory.Exists(saves))
        {
            foreach (var dir in Directory.GetDirectories(saves))
            {
                var levelDat = Path.Combine(dir, "level.dat");
                var dpDir = Path.Combine(dir, "datapacks");
                if (!File.Exists(levelDat) && !Directory.Exists(dpDir))
                    continue;

                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(dir),
                    FullPath = dir,
                    IsDirectory = true,
                    IsEnabled = true,
                    Kind = InstanceFileKind.World,
                    Title = Path.GetFileName(dir),
                    ModifiedAt = SafeGetWriteTime(levelDat, dir)
                };
                try { ContentMetadataReader.Enrich(entry); } catch { }
                worldEntries.Add(entry);
            }
        }

        worldEntries = worldEntries
            .OrderByDescending(w => w.ModifiedAt)
            .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var prev = SelectedWorld;
        AvailableWorlds.Clear();
        AvailableWorldEntries.Clear();
        foreach (var w in worldEntries)
        {
            AvailableWorlds.Add(w.Name);
            AvailableWorldEntries.Add(w);
        }

        if (!string.IsNullOrWhiteSpace(prev) && AvailableWorlds.Contains(prev))
            SelectedWorld = prev;
        else if (AvailableWorldEntries.Count > 0)
            SelectedWorld = AvailableWorldEntries[0].Name;
        else
            SelectedWorld = "";

        SelectedWorldEntry = AvailableWorldEntries.FirstOrDefault(w => string.Equals(w.Name, SelectedWorld, StringComparison.OrdinalIgnoreCase));
        NotifyDataPackStates();
    }

    private static DateTime SafeGetWriteTime(string primaryFile, string fallbackDir)
    {
        try
        {
            if (File.Exists(primaryFile)) return File.GetLastWriteTime(primaryFile);
            if (Directory.Exists(fallbackDir)) return Directory.GetLastWriteTime(fallbackDir);
        }
        catch { }
        return DateTime.MinValue;
    }

    private void RefreshDataPacks()
    {
        DataPacks.Clear();
        if (string.IsNullOrWhiteSpace(SelectedWorld)) return;
        var dpFolder = Path.Combine(Instance.Path, "saves", SelectedWorld, "datapacks");
        if (!Directory.Exists(dpFolder)) return;
        try
        {
            foreach (var f in Directory.GetFiles(dpFolder))
            {
                var ext = Path.GetExtension(f);
                var isDisabled = ext.Equals(".disabled", StringComparison.OrdinalIgnoreCase);
                var effectiveExt = Path.GetExtension(isDisabled ? f[..^9] : f);
                if (!effectiveExt.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    continue;
                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(f),
                    FullPath = f,
                    IsDirectory = false,
                    IsEnabled = !isDisabled,
                    Kind = InstanceFileKind.DataPack,
                    Title = Path.GetFileNameWithoutExtension(isDisabled ? f[..^9] : f),
                    ModifiedAt = File.GetLastWriteTime(f)
                };
                try { ContentMetadataReader.Enrich(entry); } catch { }
                DataPacks.Add(entry);
            }
            foreach (var d in Directory.GetDirectories(dpFolder))
            {
                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(d),
                    FullPath = d,
                    IsDirectory = true,
                    IsEnabled = true,
                    Kind = InstanceFileKind.DataPack,
                    Title = Path.GetFileName(d),
                    ModifiedAt = Directory.GetLastWriteTime(d)
                };
                try { ContentMetadataReader.Enrich(entry); } catch { }
                DataPacks.Add(entry);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to read datapacks", ex);
        }
        finally
        {
            NotifyDataPackStates();
        }
    }

    public void RefreshServers()
    {
        Servers.Clear();
        var file = Path.Combine(Instance.Path, "servers.dat");
        if (!File.Exists(file)) return;

        try
        {
            foreach (var s in ServersDatService.Read(file))
            {
                var entry = new InstanceFileEntry
                {
                    Name = string.IsNullOrWhiteSpace(s.Name) ? s.Ip : s.Name,
                    FullPath = file,
                    IsDirectory = false,
                    IsEnabled = true,
                    Kind = InstanceFileKind.Server,
                    Title = string.IsNullOrWhiteSpace(s.Name) ? s.Ip : s.Name,
                    Subtitle = s.Ip,
                    Meta = s.HideAddress ? "hidden address" : (s.AcceptTextures ? "accepts resource packs" : ""),
                    Description = s.Motd
                };
                if (!string.IsNullOrWhiteSpace(s.Ip)) entry.Subtitle = s.Ip;
                entry.SetPreview(s.IconBytes, 64);
                Servers.Add(entry);
                PingServerEntry(entry, s.Ip);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to read servers.dat", ex);
        }
    }

    /// <summary>Queries the server for its real name / MOTD / player count and patches the card asynchronously.</summary>
    private void PingServerEntry(InstanceFileEntry entry, string host)
    {
        _ = Task.Run(async () =>
        {
            var result = await MinecraftServerPinger.PingAsync(host);
            if (result == null) return;

            var lines = (result.Motd ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var title = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));

            void Apply()
            {
                if (!string.IsNullOrWhiteSpace(title)) entry.Title = title;
                if (lines.Length > 1) entry.Description = string.Join('\n', lines.Skip(1));
                if (result.Online > 0 || result.Max > 0)
                    entry.Meta = result.LatencyMs > 0
                        ? $"{result.Online}/{result.Max} online • {result.LatencyMs} ms"
                        : $"{result.Online}/{result.Max} online";
                if (!entry.HasPreview && result.IconBytes is { Length: > 0 })
                    entry.SetPreview(result.IconBytes, 64);
            }

            try { Dispatcher.UIThread.Post(Apply); }
            catch { Apply(); }
        });
    }

    [RelayCommand]
    private void OpenServerManager()
    {
        var path = Path.Combine(Instance.Path, "servers.dat");
        var vm = new ServerManagerViewModel(path);
        _host.NavigateToServerManager(vm, Instance, this);
    }

    [RelayCommand]
    private void OpenDataPackFolder()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(SelectedWorld))
            {
                ReportError("Select a world first.");
                return;
            }
            var baseDir = FolderOpener.ResolveInstanceFolderPath(Instance);
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                ReportError("Instance folder path is not set.");
                return;
            }
            var folder = Path.Combine(baseDir, "saves", SelectedWorld, "datapacks");
            FolderOpener.EnsureAndOpen(folder);
        }
        catch (Exception ex)
        {
            ReportError($"Failed to open datapacks folder: {ex.Message}");
        }
    }

    [RelayCommand]
    private void DeleteDataPack(InstanceFileEntry entry)
    {
        if (entry == null) return;
        try
        {
            if (Directory.Exists(entry.FullPath)) Directory.Delete(entry.FullPath, true);
            else if (File.Exists(entry.FullPath)) File.Delete(entry.FullPath);
        }
        catch (Exception ex)
        {
            ReportError($"Failed to delete {entry.Name}: {ex.Message}");
        }
        RefreshDataPacks();
    }

    [RelayCommand]
    private void OpenDataPack(InstanceFileEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.FullPath)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = entry.FullPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ReportError($"Failed to open {entry.Name}: {ex.Message}");
        }
    }

    public void ShowDataPackDetails(InstanceFileEntry entry)
    {
        if (entry == null) return;
        OnOpenProjectDetails(entry, InstanceFileKind.DataPack);
    }

    // ===== Worlds Management =====
    [ObservableProperty]
    private bool _isDeleteWorldConfirmOpen;

    [ObservableProperty]
    private InstanceFileEntry? _pendingDeleteWorld;

    public string DeleteWorldName => PendingDeleteWorld?.Title ?? PendingDeleteWorld?.Name ?? "";

    public string DeleteWorldPrompt => string.Format(L10n.T("w_delete_prompt"), DeleteWorldName);

    [ObservableProperty]
    private bool _isEditWorldOpen;

    [ObservableProperty]
    private InstanceFileEntry? _editingWorld;

    [ObservableProperty]
    private string _editingWorldName = "";

    [RelayCommand]
    public void RequestDeleteWorld(InstanceFileEntry? world)
    {
        if (world == null) return;
        PendingDeleteWorld = world;
        OnPropertyChanged(nameof(DeleteWorldName));
        OnPropertyChanged(nameof(DeleteWorldPrompt));
        IsDeleteWorldConfirmOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteWorld()
    {
        PendingDeleteWorld = null;
        IsDeleteWorldConfirmOpen = false;
    }

    [RelayCommand]
    public async Task ConfirmDeleteWorldAsync()
    {
        var world = PendingDeleteWorld;
        IsDeleteWorldConfirmOpen = false;
        PendingDeleteWorld = null;
        if (world == null) return;

        await Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(world.FullPath))
                    Directory.Delete(world.FullPath, true);
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Failed to delete world '{world.Name}'", ex);
            }
        });

        _ = WorldList.RefreshAsync();
        RefreshAvailableWorlds();
    }

    [RelayCommand]
    public void OpenEditWorldDialog(InstanceFileEntry? world)
    {
        if (world == null) return;
        EditingWorld = world;
        EditingWorldName = world.Title;
        IsEditWorldOpen = true;
    }

    [RelayCommand]
    public void CancelEditWorld()
    {
        EditingWorld = null;
        EditingWorldName = "";
        IsEditWorldOpen = false;
    }

    [RelayCommand]
    public void SaveEditWorld()
    {
        if (EditingWorld == null || string.IsNullOrWhiteSpace(EditingWorldName)) return;
        var newName = EditingWorldName.Trim();
        try
        {
            EditingWorld.Title = newName;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to rename world '{EditingWorld.Name}'", ex);
        }
        IsEditWorldOpen = false;
        EditingWorld = null;
    }

    [RelayCommand]
    public void OpenWorldFolder(InstanceFileEntry? world)
    {
        if (world == null || string.IsNullOrWhiteSpace(world.FullPath)) return;
        try
        {
            FolderOpener.EnsureAndOpen(world.FullPath);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to open world folder", ex);
        }
    }

    [RelayCommand]
    public async Task CreateWorldShortcutAsync(InstanceFileEntry? world)
    {
        if (world == null) return;
        await _host.CreateDesktopShortcutCommand.ExecuteAsync(Instance);
    }

    private static bool IsModernQuickPlaySupported(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return true;
        var parts = version.Split('.');
        if (int.TryParse(parts[0], out var major))
        {
            if (major >= 2) return true;
            if (major == 1 && parts.Length > 1 && int.TryParse(parts[1], out var minor))
            {
                return minor >= 20;
            }
        }
        return false;
    }

    [RelayCommand]
    public async Task LaunchWorldAsync(InstanceFileEntry? world)
    {
        if (world == null) return;
        SaveSettings();
        var worldFolder = !string.IsNullOrWhiteSpace(world.Name) ? world.Name : world.Title;
        string? quickPlayArg = null;
        if (IsModernQuickPlaySupported(Instance.Version))
        {
            quickPlayArg = $"--quickPlaySingleplayer \"{worldFolder}\"";
        }
        await _host.LaunchSpecificInstanceWithArgsAsync(Instance, quickPlayArg);
    }

    // ===== Servers Management =====
    [ObservableProperty]
    private bool _isDeleteServerConfirmOpen;

    [ObservableProperty]
    private InstanceFileEntry? _pendingDeleteServer;

    public string DeleteServerName => PendingDeleteServer?.Title ?? PendingDeleteServer?.Subtitle ?? "";

    public string DeleteServerPrompt => string.Format(L10n.T("sv_delete_prompt"), DeleteServerName);

    [ObservableProperty]
    private bool _isAddServerOpen;

    [ObservableProperty]
    private string _newServerName = "";

    [ObservableProperty]
    private string _newServerIp = "";

    [RelayCommand]
    public void RequestDeleteServer(InstanceFileEntry? server)
    {
        if (server == null) return;
        PendingDeleteServer = server;
        OnPropertyChanged(nameof(DeleteServerName));
        OnPropertyChanged(nameof(DeleteServerPrompt));
        IsDeleteServerConfirmOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteServer()
    {
        PendingDeleteServer = null;
        IsDeleteServerConfirmOpen = false;
    }

    [RelayCommand]
    public void ConfirmDeleteServer()
    {
        var server = PendingDeleteServer;
        IsDeleteServerConfirmOpen = false;
        PendingDeleteServer = null;
        if (server == null) return;

        var file = Path.Combine(Instance.Path, "servers.dat");
        if (File.Exists(file))
        {
            try
            {
                var existing = ServersDatService.Read(file);
                var toRemove = existing.FirstOrDefault(s => s.Ip == server.Subtitle || s.Name == server.Title);
                if (toRemove != null)
                {
                    existing.Remove(toRemove);
                    ServersDatService.Write(file, existing);
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Failed to delete server from servers.dat", ex);
            }
        }

        RefreshServers();
    }

    [RelayCommand]
    public void OpenAddServerDialog()
    {
        NewServerName = "";
        NewServerIp = "";
        IsAddServerOpen = true;
    }

    [RelayCommand]
    public void CancelAddServer()
    {
        NewServerName = "";
        NewServerIp = "";
        IsAddServerOpen = false;
    }

    [RelayCommand]
    public void SaveAddServer()
    {
        if (string.IsNullOrWhiteSpace(NewServerIp)) return;
        var name = string.IsNullOrWhiteSpace(NewServerName) ? NewServerIp.Trim() : NewServerName.Trim();
        var ip = NewServerIp.Trim();

        var file = Path.Combine(Instance.Path, "servers.dat");
        try
        {
            var list = File.Exists(file) ? ServersDatService.Read(file) : new List<ServerEntry>();
            list.Add(new ServerEntry { Name = name, Ip = ip });
            ServersDatService.Write(file, list);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to add server to servers.dat", ex);
        }

        IsAddServerOpen = false;
        NewServerName = "";
        NewServerIp = "";
        RefreshServers();
    }

    [RelayCommand]
    public async Task LaunchServerAsync(InstanceFileEntry? server)
    {
        if (server == null) return;
        SaveSettings();
        var serverAddress = server.Subtitle ?? server.Title;
        var quickPlayArg = Components.LaunchViewModel.BuildQuickPlayMultiplayerArg(Instance.Version, serverAddress);
        await _host.LaunchSpecificInstanceWithArgsAsync(Instance, quickPlayArg);
    }
}
