using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Models.Catalog;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;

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

    private readonly System.Collections.Generic.Dictionary<string, ContentUpdateCandidate> _pendingDataPackUpdates = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDataPackUpdates))]
    [NotifyPropertyChangedFor(nameof(DataPackUpdateAllText))]
    private bool _isCheckingDataPackUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDataPackUpdates))]
    [NotifyPropertyChangedFor(nameof(DataPackUpdateAllText))]
    private bool _isUpdatingDataPacks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDataPackUpdates))]
    [NotifyPropertyChangedFor(nameof(DataPackUpdateAllText))]
    private int _availableDataPackUpdatesCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DataPackUpdateAllText))]
    private string? _dataPackUpdateProgressText;

    public bool HasDataPackUpdates => !string.IsNullOrWhiteSpace(SelectedWorld) && (AvailableDataPackUpdatesCount > 0 || IsUpdatingDataPacks);

    public string DataPackUpdateAllText =>
        IsUpdatingDataPacks && !string.IsNullOrWhiteSpace(DataPackUpdateProgressText)
            ? DataPackUpdateProgressText
            : string.Format(L10n.T("fl_update_all"), AvailableDataPackUpdatesCount);

    internal ContentUpdateService? DataPackUpdateServiceOverride { get; set; }

    private void NotifyDataPackStates()
    {
        OnPropertyChanged(nameof(HasNoWorlds));
        OnPropertyChanged(nameof(HasNoSelectedWorld));
        OnPropertyChanged(nameof(HasEmptyDataPacks));
        OnPropertyChanged(nameof(HasDataPacks));
        OnPropertyChanged(nameof(HasDataPackUpdates));
        OnPropertyChanged(nameof(DataPackUpdateAllText));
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
        _pendingDataPackUpdates.Clear();
        AvailableDataPackUpdatesCount = 0;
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
        var worldEntries = InstanceWorldContent.ReadWorlds(Instance.Path);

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

    private void RefreshDataPacks()
    {
        DataPacks.Clear();
        if (InstanceWorldContent.ReadPacks(Instance.Path, SelectedWorld, DataPacks.Add))
        {
            ReapplyPendingDataPackUpdates();
            NotifyDataPackStates();
        }
        else
        {
            ReapplyPendingDataPackUpdates();
        }
    }

    private void ReapplyPendingDataPackUpdates()
    {
        var count = 0;
        foreach (var entry in DataPacks)
        {
            if (!string.IsNullOrWhiteSpace(entry.FullPath) &&
                _pendingDataPackUpdates.TryGetValue(entry.FullPath, out var candidate))
            {
                entry.AvailableUpdate = candidate;
                count++;
            }
            else if (entry.AvailableUpdate != null)
            {
                entry.AvailableUpdate = null;
            }
        }
        AvailableDataPackUpdatesCount = count;
    }

    [RelayCommand]
    public async Task CheckDataPackUpdatesAsync()
    {
        var world = SelectedWorld;
        if (IsCheckingDataPackUpdates || IsUpdatingDataPacks || string.IsNullOrWhiteSpace(world))
            return;

        IsCheckingDataPackUpdates = true;
        try
        {
            var svc = DataPackUpdateServiceOverride ?? new ContentUpdateService();
            var candidates = await svc.CheckUpdatesAsync(
                Instance,
                "datapack",
                world: world);

            if (!string.Equals(SelectedWorld, world, StringComparison.OrdinalIgnoreCase))
                return;

            _pendingDataPackUpdates.Clear();
            foreach (var c in candidates)
            {
                if (!string.IsNullOrWhiteSpace(c.CurrentFilePath))
                    _pendingDataPackUpdates[c.CurrentFilePath] = c;
            }
            ReapplyPendingDataPackUpdates();

            if (AvailableDataPackUpdatesCount == 0)
                _host.ShowToast(L10n.T("fl_updates_none"));
            else
                _host.ShowToast(string.Format(L10n.T("fl_updates_found"), AvailableDataPackUpdatesCount));
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[DataPackUpdates] Failed checking updates for world '{world}'", ex);
            if (string.Equals(SelectedWorld, world, StringComparison.OrdinalIgnoreCase))
                _host.ShowToast(string.Format(L10n.T("fl_updates_check_failed"), ex.Message));
        }
        finally
        {
            IsCheckingDataPackUpdates = false;
        }
    }

    [RelayCommand]
    public async Task UpdateDataPackAsync(InstanceFileEntry? entry)
    {
        var world = SelectedWorld;
        if (entry?.AvailableUpdate == null || entry.IsUpdating || IsUpdatingDataPacks || string.IsNullOrWhiteSpace(world))
            return;

        var candidate = entry.AvailableUpdate;
        entry.IsUpdating = true;
        try
        {
            var svc = DataPackUpdateServiceOverride ?? new ContentUpdateService();
            var result = await svc.ApplyUpdateAsync(Instance, "datapack", candidate, world: world);
            var sameWorld = string.Equals(SelectedWorld, world, StringComparison.OrdinalIgnoreCase);
            if (result.Success)
            {
                if (sameWorld)
                {
                    _pendingDataPackUpdates.Remove(candidate.CurrentFilePath);
                    entry.AvailableUpdate = null;
                    RefreshDataPacks();
                }
                _host.ShowToast(string.Format(L10n.T("fl_update_single_done"), entry.Title, candidate.LatestVersionNumber));
            }
            else if (sameWorld)
            {
                _host.ShowToast(string.Format(L10n.T("fl_update_failed"), result.Error ?? "Unknown error"));
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[DataPackUpdates] Failed updating datapack '{entry.Name}'", ex);
            if (string.Equals(SelectedWorld, world, StringComparison.OrdinalIgnoreCase))
                _host.ShowToast(string.Format(L10n.T("fl_update_failed"), ex.Message));
        }
        finally
        {
            entry.IsUpdating = false;
        }
    }

    [RelayCommand]
    public async Task UpdateAllDataPacksAsync()
    {
        var world = SelectedWorld;
        if (IsCheckingDataPackUpdates || IsUpdatingDataPacks || string.IsNullOrWhiteSpace(world))
            return;

        var outdated = DataPacks.Where(d => d.AvailableUpdate != null).ToList();
        if (outdated.Count == 0)
            return;

        var candidates = outdated.Select(d => d.AvailableUpdate!).ToList();
        IsUpdatingDataPacks = true;
        DataPackUpdateProgressText = string.Format(L10n.T("fl_updating_progress"), 0, candidates.Count);
        foreach (var entry in outdated)
            entry.IsUpdating = true;

        try
        {
            var svc = DataPackUpdateServiceOverride ?? new ContentUpdateService();
            var progress = new Progress<ContentUpdateProgress>(p =>
            {
                DataPackUpdateProgressText = string.Format(L10n.T("fl_updating_progress"), p.Completed, p.Total);
            });
            var results = await svc.ApplyUpdatesAsync(Instance, "datapack", candidates, progress, world: world);
            var sameWorld = string.Equals(SelectedWorld, world, StringComparison.OrdinalIgnoreCase);
            int ok = 0, failed = 0;
            for (int i = 0; i < results.Count; i++)
            {
                if (results[i].Success)
                {
                    ok++;
                    if (sameWorld)
                        _pendingDataPackUpdates.Remove(candidates[i].CurrentFilePath);
                }
                else
                {
                    failed++;
                }
            }
            if (sameWorld)
                RefreshDataPacks();
            if (failed == 0)
                _host.ShowToast(string.Format(L10n.T("fl_update_all_done"), ok));
            else
                _host.ShowToast(string.Format(L10n.T("fl_update_all_partial"), ok, failed));
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[DataPackUpdates] Failed batch update for world '{world}'", ex);
            if (string.Equals(SelectedWorld, world, StringComparison.OrdinalIgnoreCase))
                _host.ShowToast(string.Format(L10n.T("fl_update_failed"), ex.Message));
        }
        finally
        {
            foreach (var entry in DataPacks)
                entry.IsUpdating = false;
            DataPackUpdateProgressText = null;
            IsUpdatingDataPacks = false;
        }
    }

    public void RefreshServers()
    {
        Servers.Clear();
        InstanceServerList.Read(Instance.Path, Servers.Add, action => Dispatcher.UIThread.Post(action),
            gameVersion: Instance.Version);
    }

    [RelayCommand]
    private void OpenServerManager()
    {
        var path = InstanceServerList.FilePath(Instance.Path);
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
            if (!InstanceWorldContent.OpenPackFolder(Instance, SelectedWorld))
                ReportError("Instance folder path is not set.");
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
            InstanceWorldContent.DeletePack(entry);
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
            InstanceWorldContent.OpenPack(entry.FullPath);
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

        try
        {
            await InstanceWorldContent.DeleteWorldAsync(world);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to delete world '{world.Name}'", ex);
            ReportError($"Failed to delete world '{world.Title}': {ex.Message}");
            return;
        }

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
        var world = EditingWorld;
        var newName = EditingWorldName.Trim();
        try
        {
            InstanceWorldContent.RenameWorld(world.FullPath, newName);
            world.Title = newName;
            _ = WorldList.RefreshAsync();
            RefreshAvailableWorlds();
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to rename world '{world.Name}'", ex);
            ReportError($"Failed to rename world '{world.Title}': {ex.Message}");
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
        await _host.CreateWorldDesktopShortcutAsync(Instance, world);
    }

    [RelayCommand]
    public async Task LaunchWorldAsync(InstanceFileEntry? world)
    {
        if (world == null) return;
        SaveSettings();
        var quickPlayArg = InstanceWorldContent.QuickPlayArgument(Instance.Version, world);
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

        InstanceServerList.Remove(Instance.Path, server);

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
        if (!InstanceServerList.TryAdd(Instance.Path, NewServerName, NewServerIp)) return;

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
