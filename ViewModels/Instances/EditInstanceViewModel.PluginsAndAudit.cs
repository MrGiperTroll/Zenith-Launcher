using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.ViewModels;

public sealed partial class DuplicateModFileItem : ObservableObject
{
    private readonly Action<DuplicateModFileItem> _onDelete;
    public string FileName { get; }
    public string FullPath { get; }
    public string FileSizeDisplay { get; }
    public string ModifiedDisplay { get; }

    public DuplicateModFileItem(string fullPath, Action<DuplicateModFileItem> onDelete)
    {
        FullPath = fullPath;
        _onDelete = onDelete;
        FileName = Path.GetFileName(fullPath);
        try
        {
            var fi = new FileInfo(fullPath);
            FileSizeDisplay = $"{fi.Length / 1024.0 / 1024.0:F2} MB";
            ModifiedDisplay = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
        }
        catch
        {
            FileSizeDisplay = "";
            ModifiedDisplay = "";
        }
    }

    [RelayCommand]
    private void Delete() => _onDelete(this);
}

public sealed class DuplicateConflictGroup
{
    public string ModId { get; }
    public string Description { get; }
    public ObservableCollection<DuplicateModFileItem> Files { get; }

    public DuplicateConflictGroup(string modId, string description, IEnumerable<DuplicateModFileItem> files)
    {
        ModId = modId;
        Description = description;
        Files = new ObservableCollection<DuplicateModFileItem>(files);
    }
}

/// <summary>
/// Plugin instance UI slots (tabs, overview/mods toolbar actions) and duplicate mod conflict audit.
/// </summary>
public partial class EditInstanceViewModel
{
    public ObservableCollection<PluginInstanceTabItem> PluginTabs { get; } = new();
    public ObservableCollection<PluginInstanceActionItem> PluginOverviewActions { get; } = new();
    public bool HasPluginTabs => PluginTabs.Count > 0;
    public bool HasPluginOverviewActions => PluginOverviewActions.Count > 0;

    [ObservableProperty] private string? _activePluginTabId;
    [ObservableProperty] private Control? _activePluginTabContent;
    public bool IsPluginTabActive => !string.IsNullOrEmpty(ActivePluginTabId);

    partial void OnActivePluginTabIdChanged(string? value)
    {
        OnPropertyChanged(nameof(IsPluginTabActive));
    }

    private void OnPluginUiSlotsChanged() => RefreshPluginUiSlots();

    private void RefreshPluginUiSlots()
    {
        var pm = _host.PluginsManager;
        if (pm == null)
            return;

        PluginTabs.Clear();
        foreach (var tab in pm.GetInstanceTabs())
        {
            tab.IsActive = string.Equals(tab.FullId, ActivePluginTabId, StringComparison.OrdinalIgnoreCase);
            PluginTabs.Add(tab);
        }

        PluginOverviewActions.Clear();
        foreach (var act in pm.GetInstanceActions(Instance, InstanceActionPlacement.OverviewToolbar))
            PluginOverviewActions.Add(act);

        ModList.RefreshPluginToolbarActions(pm.GetInstanceActions(Instance, InstanceActionPlacement.ModsToolbar));

        OnPropertyChanged(nameof(HasPluginTabs));
        OnPropertyChanged(nameof(HasPluginOverviewActions));

        if (!string.IsNullOrEmpty(ActivePluginTabId))
        {
            var match = PluginTabs.FirstOrDefault(t => string.Equals(t.FullId, ActivePluginTabId, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                ActivePluginTabId = null;
                ActivePluginTabContent = null;
                SelectTab("Overview");
            }
            else
            {
                ActivePluginTabContent = ResolvePluginTabContentSafe(match);
            }
        }
    }

    private Control? ResolvePluginTabContentSafe(PluginInstanceTabItem tab)
    {
        try
        {
            return tab.Factory(PluginInstanceMapper.FromModel(Instance));
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[Plugin:{tab.PluginId}] Failed creating instance tab '{tab.SlotId}': {ex}");
            return null;
        }
    }

    [RelayCommand]
    private void SelectPluginTab(PluginInstanceTabItem? tab)
    {
        if (tab == null)
            return;

        foreach (var t in PluginTabs)
            t.IsActive = ReferenceEquals(t, tab);

        ActivePluginTabId = tab.FullId;
        ActivePluginTabContent = ResolvePluginTabContentSafe(tab);
        SelectedTab = $"plugin:{tab.FullId}";
        _host.UpdateActiveInstanceTab(Instance.Name, tab.Title);
    }

    [ObservableProperty]
    private string _modAuditMessage = "";

    /// <summary>Scans mods/ for duplicate mod ids (the classic no-start cause).</summary>
    public ObservableCollection<DuplicateConflictGroup> DuplicateConflicts { get; } = new();

    [ObservableProperty]
    private bool _isConflictDialogOpen;

    [RelayCommand]
    public void CloseConflictDialog() => IsConflictDialogOpen = false;

    /// <summary>Scans mods/ for duplicate mod ids (the classic no-start cause).</summary>
    [RelayCommand]
    public async Task AuditModsAsync()
    {
        ModAuditMessage = "";
        await CheckDuplicatesAsync(showModalIfFound: true);
        if (DuplicateConflicts.Count == 0)
        {
            ModAuditMessage = L10n.T("mods_audit_ok");
        }
        else
        {
            ModAuditMessage = string.Format(L10n.T("mods_audit_found"), DuplicateConflicts.Count);
        }
    }

    public async Task CheckDuplicatesAsync(bool showModalIfFound = true)
    {
        var dir = Path.Combine(Instance.Path, "mods");
        var conflicts = await Task.Run(() => ModConflictAudit.AnalyzeDirectory(dir));
        DuplicateConflicts.Clear();
        if (conflicts.Count == 0)
        {
            IsConflictDialogOpen = false;
            return;
        }

        foreach (var c in conflicts)
        {
            var fileItems = c.Files.Select(f =>
            {
                var full = Path.Combine(dir, f);
                return new DuplicateModFileItem(full, OnDeleteDuplicateFile);
            }).ToList();
            DuplicateConflicts.Add(new DuplicateConflictGroup(c.ModId, c.Hint, fileItems));
        }

        if (showModalIfFound && DuplicateConflicts.Count > 0)
        {
            IsConflictDialogOpen = true;
        }
    }

    private void OnDeleteDuplicateFile(DuplicateModFileItem item)
    {
        try
        {
            if (File.Exists(item.FullPath))
                File.Delete(item.FullPath);

            foreach (var grp in DuplicateConflicts.ToList())
            {
                grp.Files.Remove(item);
                if (grp.Files.Count <= 1)
                    DuplicateConflicts.Remove(grp);
            }

            if (DuplicateConflicts.Count == 0)
                IsConflictDialogOpen = false;

            _ = ModList.RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError("Failed to delete file: " + ex.Message);
        }
    }
}
