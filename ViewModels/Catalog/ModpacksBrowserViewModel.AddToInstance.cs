using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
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
    private readonly object _sessionInstalledLock = new();
    private readonly Dictionary<string, HashSet<string>> _sessionInstalledFiles = new(StringComparer.OrdinalIgnoreCase);
    private int _targetInstancesGeneration;
    private int _worldTargetsGeneration;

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

    public string ProjectSourceLabel => ProjectForAddToInstance?.IsCurseForge == true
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
    public void OpenAddToInstanceModal(ModrinthProjectItemViewModel? project)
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
        foreach (var grp in _instanceService.GetInstances()
                     .Select(i => (i.Group ?? "").Trim())
                     .Where(g => !string.IsNullOrWhiteSpace(g))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g, StringComparer.OrdinalIgnoreCase))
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
        _ = LoadAddVersionsAsync(project, _addVersionCts.Token);
    }

    private async Task LoadAddVersionsAsync(ModrinthProjectItemViewModel project, CancellationToken ct)
    {
        IsLoadingAddVersions = true;
        try
        {
            var fetched = await InstanceContentService.FetchAddVersionOptionsAsync(project, GetCurseForgeApiKey, ct);
            if (ct.IsCancellationRequested || ProjectForAddToInstance != project) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || ProjectForAddToInstance != project) return;
                var auto = AvailableAddVersions.FirstOrDefault(a => a.IsAuto);
                AvailableAddVersions.Clear();
                if (auto != null) AvailableAddVersions.Add(auto);
                foreach (var item in fetched) AvailableAddVersions.Add(item);
                if (SelectedAddVersion == null && auto != null) SelectedAddVersion = auto;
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
        var allInstances = _instanceService.GetInstances().ToList();
        var q = InstanceSearchQuery?.Trim().ToLowerInvariant() ?? "";
        var grpFilter = (SelectedAddGroup ?? "").Trim();
        bool isDatapack = SelectedProjectType == "datapack" ||
                          string.Equals(targetProject.ProjectType, "datapack", StringComparison.OrdinalIgnoreCase);

        var modalVersionNames = AvailableAddVersions
            .Select(v => v.FileName)
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .ToList();

        var candidateList = new List<(InstanceModel Inst, bool Compatible)>();
        foreach (var inst in allInstances)
        {
            if (!string.IsNullOrEmpty(q) &&
                !inst.Name.ToLowerInvariant().Contains(q) &&
                !(inst.Version ?? "").ToLowerInvariant().Contains(q) &&
                !(inst.LoaderType ?? "").ToLowerInvariant().Contains(q))
                continue;

            if (!string.IsNullOrEmpty(grpFilter) &&
                !string.Equals((inst.Group ?? "").Trim(), grpFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            bool isCompatible = InstanceContentService.IsInstanceCompatible(inst, targetProject, SelectedAddVersion, SelectedProjectType);
            if (FilterCompatibleOnly && !isCompatible)
                continue;

            candidateList.Add((inst, isCompatible));
        }

        var createdItems = new List<InstanceTargetItem>(candidateList.Count);
        foreach (var (inst, isCompatible) in candidateList
                     .OrderByDescending(x => x.Compatible)
                     .ThenBy(x => x.Inst.Name, StringComparer.OrdinalIgnoreCase))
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
        {
            _ = Task.Run(() =>
            {
                var checks = new List<(InstanceTargetItem Item, bool Installed)>(createdItems.Count);
                foreach (var item in createdItems)
                {
                    if (targetGen != _targetInstancesGeneration) return;
                    bool installed = InstanceContentService.CheckIfProjectInstalledInInstance(
                        item.Instance,
                        targetProject,
                        SelectedProjectType,
                        dir => GetTrackedFilesSnapshot(targetProject.ProjectId, dir),
                        modalVersionNames);
                    checks.Add((item, installed));
                }

                Dispatcher.UIThread.Post(() =>
                {
                    if (targetGen != _targetInstancesGeneration || !ReferenceEquals(ProjectForAddToInstance, targetProject))
                        return;

                    foreach (var (item, installed) in checks)
                        item.IsInstalled = installed;

                    OnPropertyChanged(nameof(CompatibleInstanceCount));
                    OnPropertyChanged(nameof(AddToInstanceSummaryText));
                });
            });
        }
    }

    public void OpenSelectWorldStep(InstanceModel instance)
    {
        var worldGen = Interlocked.Increment(ref _worldTargetsGeneration);
        var targetProject = ProjectForAddToInstance;
        var modalVersionNames = targetProject != null
            ? AvailableAddVersions.Select(v => v.FileName).Where(f => !string.IsNullOrWhiteSpace(f)).ToList()
            : null;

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

        _ = Task.Run(() =>
        {
            var scanned = InstanceContentService.ScanSavesWorlds(
                instance,
                targetProject,
                modalVersionNames,
                targetProject == null ? null : dir => GetTrackedFilesSnapshot(targetProject.ProjectId, dir),
                () => worldGen != _worldTargetsGeneration);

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
                                    await InstallDatapackToWorldAsync(ProjectForAddToInstance, instance, w.FolderName);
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
                                    await UninstallDatapackFromWorldAsync(ProjectForAddToInstance, instance, w.FolderName);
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
        });
    }

    private async Task InstallDatapackToWorldAsync(ModrinthProjectItemViewModel project, InstanceModel instance, string worldName)
    {
        var targetFolder = Path.Combine(instance.Path, "saves", worldName, "datapacks");
        Directory.CreateDirectory(targetFolder);
        var (fileName, _) = await InstanceContentService.DownloadProjectArtifactToFileAsync(
            project,
            instance,
            includeLoaderFilter: false,
            SelectedAddVersion,
            GetCurseForgeApiKey,
            msg => StatusText = msg,
            name => Path.Combine(targetFolder, name));
        TrackInstalledFile(targetFolder, project.ProjectId, fileName);

        project.IsInstalled = true;
    }

    private async Task InstallProjectToInstanceAsync(ModrinthProjectItemViewModel project, InstanceModel instance)
    {
        var pType = project.ProjectType ?? SelectedProjectType;
        var includeLoader = pType is "mod" or "modpack";
        var targetFolder = InstanceContentService.ResolveProjectTargetDir(instance, pType, SelectedProjectType);
        Directory.CreateDirectory(targetFolder);
        var (fileName, dest) = await InstanceContentService.DownloadProjectArtifactToFileAsync(
            project,
            instance,
            includeLoaderFilter: includeLoader,
            SelectedAddVersion,
            GetCurseForgeApiKey,
            msg => StatusText = msg,
            name => Path.Combine(targetFolder, name));
        TrackInstalledFile(targetFolder, project.ProjectId, fileName);

        await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, dest, includeFileNameKey: true, CancellationToken.None);

        project.IsInstalled = true;
    }

    private async Task UninstallProjectFromInstanceAsync(ModrinthProjectItemViewModel project, InstanceModel instance)
    {
        var pType = project.ProjectType ?? SelectedProjectType;
        var targetFolder = InstanceContentService.ResolveProjectTargetDir(instance, pType, SelectedProjectType);
        await UninstallMatchingProjectFilesAsync(project, targetFolder);
    }

    private async Task UninstallDatapackFromWorldAsync(ModrinthProjectItemViewModel project, InstanceModel instance, string worldName)
    {
        var targetFolder = Path.Combine(instance.Path, "saves", worldName, "datapacks");
        await UninstallMatchingProjectFilesAsync(project, targetFolder);
    }

    private async Task UninstallMatchingProjectFilesAsync(ModrinthProjectItemViewModel project, string targetFolder)
    {
        var modalVersionNames = ProjectForAddToInstance?.ProjectId == project.ProjectId
            ? AvailableAddVersions.Select(v => v.FileName).Where(f => !string.IsNullOrWhiteSpace(f)).ToList()
            : null;
        var tracked = GetTrackedFilesSnapshot(project.ProjectId, targetFolder);

        await Task.Run(() =>
        {
            var matches = InstanceContentService.FindMatchingProjectFiles(targetFolder, project, tracked, modalVersionNames);
            if (matches.Count == 0)
                throw new FileNotFoundException(string.Format(L10n.T("cb_delete_not_found"), project.Title));
            foreach (var file in matches) File.Delete(file);
        });
        UntrackInstalledFolder(targetFolder, project.ProjectId);

        var instancesSnapshot = _instanceService.GetInstances().ToList();
        var stillInstalled = await Task.Run(() =>
            instancesSnapshot.Any(i => InstanceContentService.CheckIfProjectInstalledInInstance(
                i,
                project,
                SelectedProjectType,
                dir => GetTrackedFilesSnapshot(project.ProjectId, dir),
                modalVersionNames)));
        if (!stillInstalled)
            project.IsInstalled = false;
    }

    private IReadOnlyCollection<string> GetTrackedFilesSnapshot(string? projectId, string folder)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return Array.Empty<string>();
        lock (_sessionInstalledLock)
        {
            return _sessionInstalledFiles.TryGetValue($"{projectId}|{folder}", out var tracked)
                ? tracked.ToArray()
                : Array.Empty<string>();
        }
    }

    private void TrackInstalledFile(string folder, string projectId, string fileName)
    {
        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(fileName)) return;
        var key = $"{projectId}|{folder}";
        lock (_sessionInstalledLock)
        {
            if (!_sessionInstalledFiles.TryGetValue(key, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _sessionInstalledFiles[key] = set;
            }
            set.Add(fileName);
        }
    }

    private void UntrackInstalledFolder(string folder, string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return;
        lock (_sessionInstalledLock)
        {
            _sessionInstalledFiles.Remove($"{projectId}|{folder}");
        }
    }
}
