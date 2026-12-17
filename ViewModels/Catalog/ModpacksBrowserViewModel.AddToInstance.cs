using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using static ZenithLauncher.Services.CatalogFirstPageCache;
using ZenithLauncher.ViewModels.Dialogs;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ModpacksBrowserViewModel
{
    [ObservableProperty] private bool _isAddToInstanceOpen;
    [ObservableProperty] private bool _isSelectWorldStep;
    [ObservableProperty] private InstanceModel? _selectedTargetInstanceForWorld;
    [ObservableProperty] private ObservableCollection<WorldTargetItem> _targetWorlds = new();
    [ObservableProperty] private bool _hasNoWorldsFound;
    [ObservableProperty] private string _instanceSearchQuery = "";
    [ObservableProperty] private ModrinthProjectItemViewModel? _projectForAddToInstance;
    [ObservableProperty] private ObservableCollection<InstanceTargetItem> _targetInstances = new();
    [ObservableProperty] private bool _filterCompatibleOnly;
    [ObservableProperty] private string _selectedAddGroup = "";
    [ObservableProperty] private ObservableCollection<string> _availableAddGroups = new();
    [ObservableProperty] private ObservableCollection<AddVersionOption> _availableAddVersions = new();
    [ObservableProperty] private AddVersionOption? _selectedAddVersion;
    [ObservableProperty] private bool _isLoadingAddVersions;
    [ObservableProperty] private string _addToInstanceStatusText = "";
    [ObservableProperty] private bool _isAddToInstanceStatusError;

    private CancellationTokenSource? _addVersionCts;
    private int _targetInstancesGeneration;
    private int _worldTargetsGeneration;

    internal Func<CatalogHit, CancellationToken, Task<List<AddVersionOption>>>? AddVersionOptionsReader { get; init; }

    public string TargetInstanceNameForWorld => SelectedTargetInstanceForWorld?.Name ?? "";
    public string TargetInstanceVersionForWorld => SelectedTargetInstanceForWorld?.DisplayVersion ?? "";
    public string? TargetInstanceIconForWorld => SelectedTargetInstanceForWorld?.IconPath;
    public bool HasTargetInstanceIconForWorld => SelectedTargetInstanceForWorld?.HasCustomIcon ?? false;
    public string AddToInstanceModalTitle => IsSelectWorldStep ? L10n.T("modal_select_world") : L10n.T("modal_add_to_instance");
    public string SelectWorldSubtitle => string.Format(L10n.T("modal_select_world_sub"), TargetInstanceNameForWorld, ProjectForAddToInstance?.Title ?? "");
    public int CompatibleInstanceCount => TargetInstances.Count(i => !i.IsInstalled);
    public bool HasAnyProfileGroups => AvailableAddGroups.Count > 1;
    public string SelectedAddGroupLabel => string.IsNullOrWhiteSpace(SelectedAddGroup) ? L10n.T("add_inst_group_all") : SelectedAddGroup;
    public string SelectedAddVersionLabel => SelectedAddVersion?.Label ?? L10n.T("add_inst_version_auto");
    public bool HasAddToInstanceStatus => !string.IsNullOrWhiteSpace(AddToInstanceStatusText);
    public bool HasNoMatchingInstances => TargetInstances.Count == 0;

    public string ProjectSourceLabel => ProjectForAddToInstance?.Origin is { } origin ? origin.DisplayName : ProjectForAddToInstance?.IsCurseForge == true
        ? L10n.T("imp_src_curseforge")
        : L10n.T("imp_src_modrinth");

    public string ProjectCompatibilitySummary
    {
        get
        {
            if (ProjectForAddToInstance == null) return "";
            var vers = ProjectForAddToInstance.GameVersionsLabel;
            var loaders = ProjectForAddToInstance.LoadersLabel;
            if (!string.IsNullOrWhiteSpace(vers) && !string.IsNullOrWhiteSpace(loaders))
                return $"{vers} • {loaders}";
            return !string.IsNullOrWhiteSpace(vers) ? vers : loaders;
        }
    }

    public bool HasProjectCompatibilitySummary => !string.IsNullOrWhiteSpace(ProjectCompatibilitySummary);

    public string AddToInstanceSummaryText
    {
        get
        {
            if (IsSelectWorldStep)
                return string.Format(L10n.T("add_inst_worlds_count"), TargetWorlds.Count);

            var allCount = _instanceService.GetInstances().Count;
            var compatCount = TargetInstances.Count(i => i.IsCompatible);
            return string.Format(L10n.T("add_inst_count_status"), TargetInstances.Count, allCount, compatCount);
        }
    }

    public string WorldsCountLabel => string.Format(L10n.T("add_inst_worlds_count"), TargetWorlds.Count);

    partial void OnInstanceSearchQueryChanged(string value) => RefreshTargetInstances();
    partial void OnFilterCompatibleOnlyChanged(bool value) => RefreshTargetInstances();
    partial void OnSelectedAddGroupChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedAddGroupLabel));
        RefreshTargetInstances();
    }
    partial void OnSelectedAddVersionChanged(AddVersionOption? value)
    {
        OnPropertyChanged(nameof(SelectedAddVersionLabel));
        RefreshTargetInstances();
    }
    partial void OnAddToInstanceStatusTextChanged(string value) => OnPropertyChanged(nameof(HasAddToInstanceStatus));

    [RelayCommand]
    private void ClearInstanceSearch() => InstanceSearchQuery = "";

    [RelayCommand]
    private void SelectAddGroup(string? group)
    {
        SelectedAddGroup = string.IsNullOrWhiteSpace(group) || group == L10n.T("add_inst_group_all") ? "" : group.Trim();
    }

    [RelayCommand]
    private void SelectAddVersion(AddVersionOption? option)
    {
        if (option != null) SelectedAddVersion = option;
    }

    [RelayCommand]
    private void ResetAddInstanceFilters()
    {
        InstanceSearchQuery = "";
        FilterCompatibleOnly = false;
        SelectedAddGroup = "";
    }

    private void ClearTargetWorlds()
    {
        foreach (var w in TargetWorlds)
        {
            w.Dispose();
        }
        TargetWorlds.Clear();
    }

    [RelayCommand]
    public void BackToInstances()
    {
        IsSelectWorldStep = false;
        SelectedTargetInstanceForWorld = null;
        ClearTargetWorlds();
        OnPropertyChanged(nameof(AddToInstanceModalTitle));
        OnPropertyChanged(nameof(IsSelectWorldStep));
        OnPropertyChanged(nameof(TargetInstanceVersionForWorld));
        OnPropertyChanged(nameof(TargetInstanceIconForWorld));
        OnPropertyChanged(nameof(HasTargetInstanceIconForWorld));
        OnPropertyChanged(nameof(AddToInstanceSummaryText));
        OnPropertyChanged(nameof(WorldsCountLabel));
        RefreshTargetInstances();
    }

    [RelayCommand]
    public void CloseAddToInstance()
    {
        _addVersionCts?.Cancel();
        _addVersionCts?.Dispose();
        _addVersionCts = null;

        IsAddToInstanceOpen = false;
        IsSelectWorldStep = false;
        SelectedTargetInstanceForWorld = null;
        ClearTargetWorlds();
        ProjectForAddToInstance = null;
        TargetInstances.Clear();
        AvailableAddVersions.Clear();
        SelectedAddVersion = null;
        AddToInstanceStatusText = "";
        IsAddToInstanceStatusError = false;
        OnPropertyChanged(nameof(AddToInstanceModalTitle));
        OnPropertyChanged(nameof(IsSelectWorldStep));
    }

    [RelayCommand]
    public void OpenAddToInstanceModal(ModrinthProjectItemViewModel? project) =>
        OpenAddToInstanceModalWithVersion(project, null);

    internal void OpenAddToInstanceModalWithVersion(ModrinthProjectItemViewModel? project, ModrinthProjectVersion? preselectVersion)
    {
        if (project == null) return;

        _addVersionCts?.Cancel();
        _addVersionCts?.Dispose();
        _addVersionCts = new CancellationTokenSource();

        ProjectForAddToInstance = project;
        InstanceSearchQuery = "";
        FilterCompatibleOnly = true;
        SelectedAddGroup = "";
        AddToInstanceStatusText = "";
        IsAddToInstanceStatusError = false;
        IsSelectWorldStep = false;
        SelectedTargetInstanceForWorld = null;
        ClearTargetWorlds();

        AvailableAddGroups.Clear();
        AvailableAddGroups.Add(L10n.T("add_inst_group_all"));
        foreach (var grp in _profiles.Groups())
        {
            AvailableAddGroups.Add(grp);
        }
        OnPropertyChanged(nameof(HasAnyProfileGroups));
        OnPropertyChanged(nameof(SelectedAddGroupLabel));

        var autoOpt = new AddVersionOption(
            "",
            L10n.T("add_inst_version_auto"),
            "",
            "",
            "",
            Array.Empty<string>(),
            Array.Empty<string>(),
            IsAuto: true);
        AvailableAddVersions.Clear();
        AvailableAddVersions.Add(autoOpt);
        SelectedAddVersion = autoOpt;

        RefreshTargetInstances();
        OnPropertyChanged(nameof(ProjectSourceLabel));
        OnPropertyChanged(nameof(ProjectCompatibilitySummary));
        OnPropertyChanged(nameof(HasProjectCompatibilitySummary));
        OnPropertyChanged(nameof(AddToInstanceModalTitle));
        OnPropertyChanged(nameof(IsSelectWorldStep));
        OnPropertyChanged(nameof(AddToInstanceSummaryText));

        IsAddToInstanceOpen = true;
        _ = LoadAddVersionsAsync(project, preselectVersion, _addVersionCts.Token);
    }

    private async Task LoadAddVersionsAsync(ModrinthProjectItemViewModel project, ModrinthProjectVersion? preselectVersion, CancellationToken ct)
    {
        IsLoadingAddVersions = true;
        try
        {
            var fetched = AddVersionOptionsReader != null
                ? await AddVersionOptionsReader(Snapshot(project), ct)
                : await InstanceContentService.FetchAddVersionOptionsAsync(Snapshot(project), GetCurseForgeApiKey, ct, Providers);
            if (ct.IsCancellationRequested || ProjectForAddToInstance != project) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || ProjectForAddToInstance != project) return;
                var prevSelected = SelectedAddVersion;
                var auto = AvailableAddVersions.FirstOrDefault(a => a.IsAuto);
                AvailableAddVersions.Clear();
                if (auto != null) AvailableAddVersions.Add(auto);
                foreach (var item in fetched) AvailableAddVersions.Add(item);

                if (preselectVersion != null)
                {
                    var match = AvailableAddVersions.FirstOrDefault(v =>
                        !v.IsAuto && string.Equals(v.Id, preselectVersion.Id, StringComparison.OrdinalIgnoreCase))
                        ?? AvailableAddVersions.FirstOrDefault(v =>
                            !v.IsAuto && !string.IsNullOrWhiteSpace(preselectVersion.VersionNumber) &&
                            string.Equals(v.Label, preselectVersion.VersionNumber, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                        SelectedAddVersion = match;
                }

                if (SelectedAddVersion == null && auto != null) SelectedAddVersion = auto;
                if (ReferenceEquals(prevSelected, SelectedAddVersion))
                    RefreshTargetInstances();
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { LauncherLog.Error("Failed to load catalog installation versions", ex); }
        finally
        {
            if (!ct.IsCancellationRequested)
                await Dispatcher.UIThread.InvokeAsync(() => IsLoadingAddVersions = false);
        }
    }

    private void RefreshTargetInstances()
    {
        var targetProject = ProjectForAddToInstance;
        if (targetProject == null) return;

        var targetGen = Interlocked.Increment(ref _targetInstancesGeneration);
        TargetInstances.Clear();
        var effectiveType = string.IsNullOrWhiteSpace(targetProject.ProjectType) ? SelectedProjectType : targetProject.ProjectType;
        bool isDatapack = string.Equals(effectiveType, "datapack", StringComparison.OrdinalIgnoreCase);

        var modalVersionNames = GetModalVersionFileNames();

        var candidateList = _profiles.Candidates(Snapshot(targetProject), InstanceSearchQuery, SelectedAddGroup,
            SelectedAddVersion, SelectedProjectType, FilterCompatibleOnly);
        var createdItems = new List<InstanceTargetItem>(candidateList.Count);
        foreach (var (inst, isCompatible) in candidateList)
        {
            var item = new InstanceTargetItem(
                inst,
                isInstalled: false,
                isDatapack,
                isCompatible,
                async (target) =>
                {
                    if (ProjectForAddToInstance == null) return;
                    if (isDatapack)
                    {
                        OpenSelectWorldStep(target.Instance);
                    }
                    else
                    {
                        try
                        {
                            IsAddToInstanceStatusError = false;
                            AddToInstanceStatusText = "";
                            await InstallProjectToInstanceAsync(ProjectForAddToInstance, target.Instance);
                            OnPropertyChanged(nameof(CompatibleInstanceCount));
                            OnPropertyChanged(nameof(AddToInstanceSummaryText));
                        }
                        catch (Exception ex)
                        {
                            IsAddToInstanceStatusError = true;
                            AddToInstanceStatusText = ex.Message;
                            throw;
                        }
                    }
                },
                async (target) =>
                {
                    if (ProjectForAddToInstance == null) return;
                    try
                    {
                        IsAddToInstanceStatusError = false;
                        AddToInstanceStatusText = "";
                        await UninstallProjectFromInstanceAsync(ProjectForAddToInstance, target.Instance);
                        OnPropertyChanged(nameof(CompatibleInstanceCount));
                        OnPropertyChanged(nameof(AddToInstanceSummaryText));
                    }
                    catch (Exception ex)
                    {
                        IsAddToInstanceStatusError = true;
                        AddToInstanceStatusText = ex.Message;
                        throw;
                    }
                });
            createdItems.Add(item);
            TargetInstances.Add(item);
        }
        OnPropertyChanged(nameof(CompatibleInstanceCount));
        OnPropertyChanged(nameof(HasNoMatchingInstances));
        OnPropertyChanged(nameof(AddToInstanceSummaryText));

        if (!isDatapack && createdItems.Count > 0)
            _ = ApplyCandidateFlagsAsync();

        async Task ApplyCandidateFlagsAsync()
        {
            var flags = await _profiles.CheckCandidatesAsync(createdItems.Select(item => item.Instance).ToList(),
                Snapshot(targetProject), SelectedProjectType, modalVersionNames,
                () => targetGen != _targetInstancesGeneration).ConfigureAwait(false);
            if (targetGen != _targetInstancesGeneration) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (targetGen != _targetInstancesGeneration || !ReferenceEquals(ProjectForAddToInstance, targetProject))
                    return;
                for (int i = 0; i < flags.Length; i++) createdItems[i].IsInstalled = flags[i];
                OnPropertyChanged(nameof(CompatibleInstanceCount));
                OnPropertyChanged(nameof(AddToInstanceSummaryText));
            });
        }
    }

    public void OpenSelectWorldStep(InstanceModel instance)
    {
        var worldGen = Interlocked.Increment(ref _worldTargetsGeneration);
        var targetProject = ProjectForAddToInstance;
        var modalVersionNames = targetProject != null ? GetModalVersionFileNames() : null;

        SelectedTargetInstanceForWorld = instance;
        ClearTargetWorlds();
        AddToInstanceStatusText = "";
        IsAddToInstanceStatusError = false;
        HasNoWorldsFound = false;
        IsSelectWorldStep = true;
        OnPropertyChanged(nameof(TargetInstanceNameForWorld));
        OnPropertyChanged(nameof(TargetInstanceVersionForWorld));
        OnPropertyChanged(nameof(TargetInstanceIconForWorld));
        OnPropertyChanged(nameof(HasTargetInstanceIconForWorld));
        OnPropertyChanged(nameof(AddToInstanceModalTitle));
        OnPropertyChanged(nameof(SelectWorldSubtitle));
        OnPropertyChanged(nameof(IsSelectWorldStep));
        OnPropertyChanged(nameof(AddToInstanceSummaryText));
        OnPropertyChanged(nameof(WorldsCountLabel));

        _ = LoadWorldsAsync();

        async Task LoadWorldsAsync()
        {
            var scanned = await _profiles.ScanWorldsAsync(instance, targetProject == null ? null : Snapshot(targetProject),
                modalVersionNames, () => worldGen != _worldTargetsGeneration).ConfigureAwait(false);
            if (worldGen != _worldTargetsGeneration) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (worldGen != _worldTargetsGeneration || !ReferenceEquals(SelectedTargetInstanceForWorld, instance))
                    return;

                ClearTargetWorlds();
                foreach (var wInfo in scanned)
                {
                    var worldItem = new WorldTargetItem(
                        wInfo.FolderName,
                        wInfo.DisplayName,
                        wInfo.WorldDir,
                        wInfo.MetaSummary,
                        wInfo.IsInstalled,
                        async (w) =>
                        {
                            if (ProjectForAddToInstance != null)
                            {
                                try
                                {
                                    IsAddToInstanceStatusError = false;
                                    AddToInstanceStatusText = "";
                                    await InstallProjectToInstanceAsync(ProjectForAddToInstance, instance, w.FolderName);
                                }
                                catch (Exception ex)
                                {
                                    IsAddToInstanceStatusError = true;
                                    AddToInstanceStatusText = ex.Message;
                                    throw;
                                }
                            }
                        },
                        async (w) =>
                        {
                            if (ProjectForAddToInstance != null)
                            {
                                try
                                {
                                    IsAddToInstanceStatusError = false;
                                    AddToInstanceStatusText = "";
                                    await UninstallProjectFromInstanceAsync(ProjectForAddToInstance, instance, w.FolderName);
                                }
                                catch (Exception ex)
                                {
                                    IsAddToInstanceStatusError = true;
                                    AddToInstanceStatusText = ex.Message;
                                    throw;
                                }
                            }
                        });
                    TargetWorlds.Add(worldItem);
                }

                HasNoWorldsFound = TargetWorlds.Count == 0;
                OnPropertyChanged(nameof(WorldsCountLabel));
            });
        }
    }

    private async Task InstallProjectToInstanceAsync(ModrinthProjectItemViewModel project,
        InstanceModel instance, string? world = null)
    {
        await _profiles.InstallAsync(Snapshot(project), instance, SelectedProjectType, world,
            SelectedAddVersion, GetCurseForgeApiKey, msg => StatusText = msg, providers: Providers, downloads: DownloadService);
        project.IsInstalled = true;
        _onInstanceContentChanged?.Invoke();
    }

    private async Task UninstallProjectFromInstanceAsync(ModrinthProjectItemViewModel project,
        InstanceModel instance, string? world = null)
    {
        var modalVersionNames = ProjectForAddToInstance?.ProjectId == project.ProjectId
            ? GetModalVersionFileNames()
            : null;
        if (!await _profiles.RemoveAndCheckRemainingAsync(Snapshot(project), instance, SelectedProjectType, world, modalVersionNames))
            project.IsInstalled = false;
        _onInstanceContentChanged?.Invoke();
    }

    private List<string> GetModalVersionFileNames() =>
        AvailableAddVersions
            .SelectMany(v => string.IsNullOrWhiteSpace(v.FileName)
                ? Array.Empty<string>()
                : new[] { v.FileName, CatalogDownloadHelper.SanitizeFileName(v.FileName) })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
