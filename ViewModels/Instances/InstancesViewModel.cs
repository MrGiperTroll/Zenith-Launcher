using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels.Components;

public partial class InstanceGroupSection : ObservableObject
{
    public string GroupKey { get; }
    public bool IsUngrouped { get; }
    public string HeaderTitle { get; }
    public ObservableCollection<InstanceModel> Items { get; }

    [ObservableProperty] private bool _isExpanded = true;

    public InstanceGroupSection(string groupKey, bool isUngrouped, string headerTitle, IEnumerable<InstanceModel> items)
    {
        GroupKey = groupKey;
        IsUngrouped = isUngrouped;
        HeaderTitle = headerTitle;
        Items = new ObservableCollection<InstanceModel>(items);
    }

    [RelayCommand]
    public void ToggleExpand() => IsExpanded = !IsExpanded;
}

/// <summary>
/// Core coordinator for installed profile collections: grouping, filtering,
/// selection, reordering, and host/navigation delegation.
/// </summary>
public partial class InstancesViewModel : ViewModelBase
{
    private readonly IInstanceService _instanceService;
    private readonly ModLoaderService _modLoaderService;
    private readonly Func<LaunchViewModel> _getLaunch;
    private readonly Func<NavigationViewModel> _getNavigation;
    private readonly Func<MainWindowViewModel> _getHost;

    private string? _preRenameName;
    private InstanceModel? _prevSelectedInstance;

    public Action<string>? OnStatusChanged { get; set; }
    public Action? SaveLauncherConfigRequested { get; set; }
    public Action? RefreshStateRequested { get; set; }
    public Action? UpdateJavaDisplayRequested { get; set; }
    public Func<string>? GetCurseForgeApiKey { get; set; }
    internal Action<string>? FolderOpenHandler { get; set; }
    public Action? CloseDialogsRequested { get; set; }

    [ObservableProperty] private bool _showReleases = true;
    [ObservableProperty] private bool _showSnapshots = false;
    [ObservableProperty] private bool _showBetas = false;
    [ObservableProperty] private bool _showAlphas = false;

    partial void OnShowReleasesChanged(bool value) => FilterVersions();
    partial void OnShowSnapshotsChanged(bool value) => FilterVersions();
    partial void OnShowBetasChanged(bool value) => FilterVersions();
    partial void OnShowAlphasChanged(bool value) => FilterVersions();

    [ObservableProperty] private bool _useFlatVersionList = false;
    partial void OnUseFlatVersionListChanged(bool value) => SaveLauncherConfigRequested?.Invoke();

    [ObservableProperty]
    private ObservableCollection<string> _directoryModes = new() { "Separate directory for each instance", "Family", "Do not use separate directories" };

    [ObservableProperty]
    private string _selectedDirectoryMode = "Separate directory for each instance";
    partial void OnSelectedDirectoryModeChanged(string value) => SaveLauncherConfigRequested?.Invoke();

    [ObservableProperty]
    private ObservableCollection<string> _javaModes = new() { "Recommended", "System", "Custom" };

    [ObservableProperty]
    private string _selectedJavaMode = "Recommended";

    public ObservableCollection<InstanceModel> Instances { get; } = new();
    public ObservableCollection<InstanceModel> FilteredInstances { get; } = new();
    public ObservableCollection<InstanceGroupSection> GroupedInstances { get; } = new();
    public ObservableCollection<string> ProfileGroups { get; } = new();
    private readonly Dictionary<string, bool> _groupExpandedStates = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty] private string _selectedProfileGroup = "";
    [ObservableProperty] private bool _hasProfileGroups;

    public bool IsAllGroupsSelected => string.IsNullOrEmpty(SelectedProfileGroup);
    public string SelectedProfileGroupDisplay => IsAllGroupsSelected ? L10n.T("grp_all") : SelectedProfileGroup;

    partial void OnSelectedProfileGroupChanged(string value)
    {
        RebuildFilteredInstances();
        OnPropertyChanged(nameof(IsAllGroupsSelected));
        OnPropertyChanged(nameof(SelectedProfileGroupDisplay));
    }

    [ObservableProperty] private bool _isGroupDialogOpen;
    [ObservableProperty] private InstanceModel? _pendingGroupInstance;
    [ObservableProperty] private string _editingGroupName = "";

    [ObservableProperty] private InstanceModel? _selectedInstance;
    [ObservableProperty] private string _selectedInstanceId = string.Empty;
    [ObservableProperty] private string _selectedInstanceName = "No Profile Selected";
    [ObservableProperty] private string _selectedInstanceDetails = "Click '+ Create Profile' to begin";
    [ObservableProperty] private bool _hasInstances;

    [ObservableProperty] private bool _isRightSidebarOpen;
    [ObservableProperty] private bool _isCreateDialogOpen;
    [ObservableProperty] private string _effectiveJavaPath = "";

    public Action<bool>? SetIsDeleteConfirmOpen { get; set; }
    public Func<bool>? GetIsDeleteConfirmOpen { get; set; }
    public Action<InstanceModel?>? SetPendingDeleteInstance { get; set; }
    public Func<InstanceModel?>? GetPendingDeleteInstance { get; set; }

    public bool IsDeleteConfirmOpen
    {
        get => GetIsDeleteConfirmOpen?.Invoke() ?? false;
        set => SetIsDeleteConfirmOpen?.Invoke(value);
    }

    public InstanceModel? PendingDeleteInstance
    {
        get => GetPendingDeleteInstance?.Invoke();
        set => SetPendingDeleteInstance?.Invoke(value);
    }

    public InstancesViewModel(
        IInstanceService instanceService,
        ModLoaderService modLoaderService,
        Func<LaunchViewModel> getLaunch,
        Func<NavigationViewModel> getNavigation,
        Func<MainWindowViewModel> getHost)
    {
        _instanceService = instanceService;
        _modLoaderService = modLoaderService;
        _getLaunch = getLaunch;
        _getNavigation = getNavigation;
        _getHost = getHost;
    }

    public void RefreshGroupsAndFilter()
    {
        var groups = Instances
            .Select(i => i.Group?.Trim() ?? "")
            .Where(g => g.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!ProfileGroups.SequenceEqual(groups))
        {
            ProfileGroups.Clear();
            foreach (var g in groups)
                ProfileGroups.Add(g);
        }

        HasProfileGroups = ProfileGroups.Count > 0;
        if (!string.IsNullOrEmpty(SelectedProfileGroup) &&
            !ProfileGroups.Contains(SelectedProfileGroup, StringComparer.OrdinalIgnoreCase))
        {
            SelectedProfileGroup = "";
        }
        else
        {
            RebuildFilteredInstances();
        }
    }

    public void RebuildFilteredInstances()
    {
        var desiredFiltered = new List<InstanceModel>(Instances.Count);
        foreach (var inst in Instances)
        {
            if (string.IsNullOrEmpty(SelectedProfileGroup) ||
                string.Equals(inst.Group?.Trim(), SelectedProfileGroup, StringComparison.OrdinalIgnoreCase))
            {
                desiredFiltered.Add(inst);
            }
        }

        if (!FilteredInstances.SequenceEqual(desiredFiltered))
        {
            FilteredInstances.Clear();
            foreach (var inst in desiredFiltered)
                FilteredInstances.Add(inst);
        }

        foreach (var existing in GroupedInstances)
            _groupExpandedStates[existing.GroupKey] = existing.IsExpanded;

        if (!HasProfileGroups)
        {
            if (GroupedInstances.Count > 0)
                GroupedInstances.Clear();
            return;
        }

        var desiredGroups = new List<(string key, bool isUngrouped, string title, List<InstanceModel> items)>();
        if (string.IsNullOrEmpty(SelectedProfileGroup))
        {
            var ungrouped = desiredFiltered.Where(i => string.IsNullOrWhiteSpace(i.Group)).ToList();
            if (ungrouped.Count > 0)
                desiredGroups.Add(("", true, L10n.T("grp_ungrouped"), ungrouped));

            foreach (var grp in ProfileGroups)
            {
                var items = desiredFiltered
                    .Where(i => string.Equals(i.Group?.Trim(), grp, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (items.Count > 0)
                    desiredGroups.Add((grp, false, grp, items));
            }
        }
        else if (desiredFiltered.Count > 0)
        {
            desiredGroups.Add((SelectedProfileGroup, false, SelectedProfileGroup, desiredFiltered));
        }

        bool groupsUnchanged = GroupedInstances.Count == desiredGroups.Count;
        if (groupsUnchanged)
        {
            for (int i = 0; i < desiredGroups.Count; i++)
            {
                var existingSec = GroupedInstances[i];
                var target = desiredGroups[i];
                if (!string.Equals(existingSec.GroupKey, target.key, StringComparison.OrdinalIgnoreCase) ||
                    !existingSec.Items.SequenceEqual(target.items))
                {
                    groupsUnchanged = false;
                    break;
                }
            }
        }

        if (groupsUnchanged)
            return;

        GroupedInstances.Clear();
        foreach (var (key, isUngrouped, title, items) in desiredGroups)
        {
            var sec = new InstanceGroupSection(key, isUngrouped, title, items);
            if (_groupExpandedStates.TryGetValue(key, out var exp))
                sec.IsExpanded = exp;
            GroupedInstances.Add(sec);
        }
    }

    [RelayCommand]
    public void SelectProfileGroup(string? group)
    {
        SelectedProfileGroup = group?.Trim() ?? "";
    }

    [RelayCommand]
    public void OpenGroupDialog(InstanceModel? instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;
        PendingGroupInstance = inst;
        EditingGroupName = inst.Group ?? "";
        IsGroupDialogOpen = true;
    }

    [RelayCommand]
    public void PickGroupSuggestion(string? group)
    {
        EditingGroupName = group?.Trim() ?? "";
    }

    [RelayCommand]
    public async Task SaveGroupDialogAsync()
    {
        var inst = PendingGroupInstance;
        if (inst == null) return;

        inst.Group = EditingGroupName?.Trim() ?? "";
        IsGroupDialogOpen = false;
        PendingGroupInstance = null;

        try { await _instanceService.SaveInstanceAsync(inst); }
        catch (OperationCanceledException) { RefreshGroupsAndFilter(); return; }
        RefreshGroupsAndFilter();
        OnStatusChanged?.Invoke(string.IsNullOrWhiteSpace(inst.Group)
            ? string.Format(L10n.T("grp_cleared_status"), inst.Name)
            : string.Format(L10n.T("grp_saved_status"), inst.Name, inst.Group));
    }

    [RelayCommand]
    public void CloseGroupDialog()
    {
        IsGroupDialogOpen = false;
        PendingGroupInstance = null;
    }

    internal void DetachSelectedInstance()
    {
        if (_prevSelectedInstance != null)
            _prevSelectedInstance.PropertyChanged -= OnInstancePropertyChanged;
        _prevSelectedInstance = null;
    }

    partial void OnSelectedInstanceChanged(InstanceModel? value)
    {
        var launch = _getLaunch();
        launch.IsLaunching = value != null && launch.IsInstanceLaunching(value.Id);
        launch.NotifyInstanceChanged();
        UpdateJavaDisplayRequested?.Invoke();
        _preRenameName = value?.Name;

        if (!ReferenceEquals(_prevSelectedInstance, value))
        {
            DetachSelectedInstance();
            _prevSelectedInstance = value;
            if (value != null)
                value.PropertyChanged += OnInstancePropertyChanged;
        }
    }

    private void OnInstancePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstanceModel.IsRunning) || e.PropertyName == nameof(InstanceModel.IsLaunching))
        {
            var launch = _getLaunch();
            launch.NotifyInstanceChanged();
            if (e.PropertyName == nameof(InstanceModel.IsLaunching) && ReferenceEquals(sender, SelectedInstance))
                launch.IsLaunching = SelectedInstance!.IsLaunching;
        }
    }

    public async void OnInstanceNameLostFocus() => await OnInstanceNameLostFocusAsync();

    internal async Task OnInstanceNameLostFocusAsync()
    {
        var target = SelectedInstance;
        if (target == null) return;
        var currentName = target.Name;
        var previousName = _preRenameName;
        if (string.Equals(currentName, previousName, StringComparison.Ordinal)) return;

        try
        {
            var (ok, error) = await _instanceService.RenameInstanceAsync(target, currentName);
            if (!ok)
            {
                target.Name = previousName ?? currentName;
                OnStatusChanged?.Invoke(error ?? "");
            }
            else
            {
                if (ReferenceEquals(SelectedInstance, target))
                    _preRenameName = target.Name;
                RefreshStateRequested?.Invoke();
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to rename profile '{target.Name}' on focus lost", ex);
            target.Name = previousName ?? currentName;
            OnStatusChanged?.Invoke(L10n.T("rename_error"));
        }
    }

    public void ReorderInstance(string movedId, string targetId, bool dropAfter, bool save = true)
    {
        try
        {
            _instanceService.ReorderInstances(movedId, targetId, dropAfter, save);
            var moved = Instances.FirstOrDefault(i => i.Id == movedId);
            if (moved == null) return;

            var all = _instanceService.GetInstances().ToList();
            int newIdx = all.FindIndex(i => i.Id == movedId);
            int oldIdx = Instances.IndexOf(moved);

            if (oldIdx < 0 || newIdx < 0) return;
            newIdx = Math.Clamp(newIdx, 0, Instances.Count - 1);
            oldIdx = Math.Clamp(oldIdx, 0, Instances.Count - 1);

            if (oldIdx != newIdx)
            {
                var item = Instances[oldIdx];
                Instances.RemoveAt(oldIdx);
                Instances.Insert(newIdx, item);
                RebuildFilteredInstances();
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("ReorderInstance failed", ex);
        }
    }

    public void PersistInstanceOrder()
    {
        var ids = Instances.Select(i => i.Id).ToList();
        _instanceService.SetInstanceOrder(ids);
    }

    [RelayCommand]
    public void SelectInstance(InstanceModel instance)
    {
        if (instance == null) return;
        _instanceService.SetSelectedInstance(instance.Id);
        SelectedInstanceId = instance.Id;

        foreach (var inst in Instances)
            inst.IsSelected = (inst.Id == instance.Id);

        SelectedInstance = instance;
        SelectedInstanceName = instance.Name;
        SelectedInstanceDetails = instance.DisplayVersion;
        IsRightSidebarOpen = true;
    }

    [RelayCommand]
    public void CloseRightSidebar() => IsRightSidebarOpen = false;
}
