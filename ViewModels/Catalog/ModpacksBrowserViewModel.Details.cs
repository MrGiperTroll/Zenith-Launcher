using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Common.Utils;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ModpacksBrowserViewModel
{
    private const int DetailVersionsPageSize = 15;

    private string _versionSortColumn = "published";
    private bool _versionSortDescending = true;

    public bool IsVersionNumberSort => _versionSortColumn == "version";
    public bool IsGameVersionSort => _versionSortColumn == "gameVersion";
    public bool IsVersionPlatformSort => _versionSortColumn == "platform";
    public bool IsVersionPublishedSort => _versionSortColumn == "published";
    public bool IsVersionDownloadsSort => _versionSortColumn == "downloads";
    public double VersionSortAngle => _versionSortDescending ? 0 : 180;

    [RelayCommand]
    public void SortVersions(string? column)
    {
        if (column is not ("version" or "gameVersion" or "platform" or "published" or "downloads"))
            return;

        _versionSortDescending = _versionSortColumn == column
            ? !_versionSortDescending
            : column is "published" or "downloads";
        _versionSortColumn = column;
        CurrentVersionPage = 1;
        OnPropertyChanged(nameof(IsVersionNumberSort));
        OnPropertyChanged(nameof(IsGameVersionSort));
        OnPropertyChanged(nameof(IsVersionPlatformSort));
        OnPropertyChanged(nameof(IsVersionPublishedSort));
        OnPropertyChanged(nameof(IsVersionDownloadsSort));
        OnPropertyChanged(nameof(VersionSortAngle));
        RefreshPagination();
    }

    private IEnumerable<ModrinthProjectVersion> SortDetailVersions(IEnumerable<ModrinthProjectVersion> versions)
    {
        var naturalComparer = Comparer<string>.Create(CompareVersionLabels);
        IOrderedEnumerable<ModrinthProjectVersion> sorted = _versionSortColumn switch
        {
            "version" => _versionSortDescending
                ? versions.OrderByDescending(v => v.VersionNumber, naturalComparer)
                : versions.OrderBy(v => v.VersionNumber, naturalComparer),
            "gameVersion" => _versionSortDescending
                ? versions.OrderByDescending(v => v.PrimaryGameVersion, naturalComparer)
                : versions.OrderBy(v => v.PrimaryGameVersion, naturalComparer),
            "platform" => _versionSortDescending
                ? versions.OrderByDescending(v => v.PrimaryLoader, StringComparer.OrdinalIgnoreCase)
                : versions.OrderBy(v => v.PrimaryLoader, StringComparer.OrdinalIgnoreCase),
            "downloads" => _versionSortDescending
                ? versions.OrderByDescending(v => v.Downloads)
                : versions.OrderBy(v => v.Downloads),
            _ => _versionSortDescending
                ? versions.OrderByDescending(v => v.DatePublished)
                : versions.OrderBy(v => v.DatePublished)
        };
        // Stable tie breakers keep page boundaries deterministic across refreshes.
        return sorted.ThenByDescending(v => v.DatePublished).ThenBy(v => v.Id, StringComparer.Ordinal);
    }

    // Compare digit runs numerically (1.9 < 1.10), including non-SemVer release labels.
    private static int CompareVersionLabels(string? left, string? right)
    {
        left ??= "";
        right ??= "";
        int i = 0, j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (char.IsAsciiDigit(left[i]) && char.IsAsciiDigit(right[j]))
            {
                int leftStart = i, rightStart = j;
                while (i < left.Length && char.IsAsciiDigit(left[i])) i++;
                while (j < right.Length && char.IsAsciiDigit(right[j])) j++;
                while (leftStart < i - 1 && left[leftStart] == '0') leftStart++;
                while (rightStart < j - 1 && right[rightStart] == '0') rightStart++;
                int result = (i - leftStart).CompareTo(j - rightStart);
                if (result != 0) return result;
                result = string.Compare(left, leftStart, right, rightStart, i - leftStart, StringComparison.Ordinal);
                if (result != 0) return result;
            }
            else
            {
                int result = char.ToUpperInvariant(left[i]).CompareTo(char.ToUpperInvariant(right[j]));
                if (result != 0) return result;
                i++;
                j++;
            }
        }
        return (left.Length - i).CompareTo(right.Length - j);
    }

    [ObservableProperty] private ModrinthProjectItemViewModel? _selectedProject;

    public bool IsDetailsOpen => SelectedProject != null;
    private ModrinthProjectItemViewModel? _leavingItem;
    private ModrinthFullProject? _leavingProject;
    public ModrinthProjectItemViewModel? DetailsProject => SelectedProject ?? _leavingItem;
    public ModrinthFullProject? DisplayedProject => FullProject ?? _leavingProject;

    // Keep only presentation data alive. Commands and request cancellation still
    // use the real selection, which clears synchronously on Back.
    internal void RetainDetailPage()
    {
        _leavingItem = SelectedProject;
        _leavingProject = FullProject;
    }

    internal void ReleaseDetailPage()
    {
        if (_leavingItem == null && _leavingProject == null) return;
        var previous = _leavingProject;
        _leavingItem = null;
        _leavingProject = null;
        if (previous != null && previous != FullProject) previous.Dispose();
        OnPropertyChanged(nameof(DetailsProject));
        OnPropertyChanged(nameof(DisplayedProject));
    }

    public bool InstallButtonVisible => SelectedProject != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayedProject))]
    private ModrinthFullProject? _fullProject;

    partial void OnFullProjectChanging(ModrinthFullProject? value)
    {
        var oldProject = _fullProject == _leavingProject ? null : _fullProject;
        var oldHeader = HeaderImage;
        if (oldHeader != null)
            HeaderImage = null;
        if (oldProject != null || oldHeader != null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { oldProject?.Dispose(); } catch { }
                try { oldHeader?.Dispose(); } catch { }
            }, DispatcherPriority.Background);
        }
    }

    [ObservableProperty]
    private Bitmap? _headerImage;

    public IReadOnlyList<ModrinthGalleryItem> GalleryItems =>
        DisplayedProject?.Gallery ?? (IReadOnlyList<ModrinthGalleryItem>)Array.Empty<ModrinthGalleryItem>();

    public bool HasGalleryItems => GalleryItems.Count > 0;

    [ObservableProperty]
    private bool _fullProjectBusy;

    /// <summary>Body text with raw HTML tags stripped for display.</summary>
    public string CleanBody => FullProject == null ? "" : MarkdownSanitizer.Clean(FullProject.Body);

    [ObservableProperty]
    private string _selectedDetailTab = "description";

    [ObservableProperty]
    private bool _showAllVersions = true;

    [ObservableProperty]
    private string _versionFilter = "";

    /// <summary>MC version selected in the Compatibility sidebar. Empty = use instance version.</summary>
    [ObservableProperty]
    private string _selectedCompatibilityVersion = "";

    /// <summary>String Id of the currently selected version row (for green highlight binding).</summary>
    [ObservableProperty]
    private string _selectedVersionId = "";

    [ObservableProperty]
    private ModrinthGalleryItem? _activeGalleryModalItem;

    [ObservableProperty]
    private double _galleryZoom = 1.0;

    public bool IsGalleryModalOpen => ActiveGalleryModalItem != null;

    [ObservableProperty]
    private ModrinthProjectVersion? _selectedDetailVersion;

    public bool IsVersionDetailActive => SelectedDetailVersion != null;

    public GameVersionFilterViewModel GameVersionFilter { get; } = new();

    [ObservableProperty]
    private string _selectedFilterGameVersion = "All versions";

    [ObservableProperty]
    private string _selectedFilterPlatform = "All platforms";

    [ObservableProperty]
    private IReadOnlyList<string> _filterGameVersions = new[] { "All versions" };

    [ObservableProperty]
    private IReadOnlyList<string> _filterPlatforms = new[] { "All platforms" };

    [ObservableProperty]
    private ObservableCollection<FilterCheckItem> _platformFilterItems = new();

    [ObservableProperty]
    private string _sourceTabBeforeDetail = "versions";

    [ObservableProperty]
    private int _currentVersionPage = 1;

    /// <summary>Version row currently selected in the Versions tab.</summary>
    [ObservableProperty]
    private ModrinthProjectVersion? _selectedVersionForDetails;

    private List<ModrinthProjectVersion> _allVersions = new();
    private bool _syncingPlatformFilter;
    private CancellationTokenSource? _fullProjectCts;
    private ModrinthProjectItemViewModel? _prevSelectedProject;
    private PropertyChangedEventHandler? _selectedProjectPropChanged;

    partial void OnSelectedCompatibilityVersionChanged(string value)
    {
        OnPropertyChanged(nameof(VersionList));
        OnPropertyChanged(nameof(IsCompatibilityFilterActive));
        OnPropertyChanged(nameof(CompatibilityVersions));
    }

    partial void OnSelectedVersionForDetailsChanged(ModrinthProjectVersion? value)
    {
        SelectedVersionId = value?.Id ?? "";
        OnPropertyChanged(nameof(ReinstallText));
    }

    public bool IsCompatibilityFilterActive => !string.IsNullOrWhiteSpace(SelectedCompatibilityVersion);

    /// <summary>
    /// GameVersions from the project + the instance version (if not already present),
    /// sorted newest→oldest. Used by the Compatibility sidebar.
    /// </summary>
    public IReadOnlyList<string> CompatibilityVersions =>
        CatalogMergeHelper.BuildCompatibilityVersions(
            FullProject?.GameVersions ?? SelectedProject?.GameVersions,
            SelectedVersion,
            pinContextVersionFirst: false);

    [RelayCommand]
    private void SelectCompatibilityVersion(string version)
    {
        SelectedCompatibilityVersion = version;
    }

    [RelayCommand]
    private void ClearCompatibilityFilter()
    {
        SelectedCompatibilityVersion = "";
    }

    partial void OnSelectedDetailTabChanged(string value)
    {
        SelectedDetailVersion = null;
        OnPropertyChanged(nameof(IsVersionDetailActive));
        OnPropertyChanged(nameof(IsDescriptionTab));
        OnPropertyChanged(nameof(IsGalleryTab));
        OnPropertyChanged(nameof(IsChangelogTab));
        OnPropertyChanged(nameof(IsVersionsTab));
        OnPropertyChanged(nameof(VersionList));

        if (FullProject?.Gallery != null && !IsGalleryTab)
        {
            foreach (var g in FullProject.Gallery)
                g.UnloadImage();
        }
    }

    public bool IsDescriptionTab => SelectedDetailTab.Equals("description", StringComparison.OrdinalIgnoreCase);
    public bool IsGalleryTab => SelectedDetailTab.Equals("gallery", StringComparison.OrdinalIgnoreCase);
    public bool IsChangelogTab => SelectedDetailTab.Equals("changelog", StringComparison.OrdinalIgnoreCase);
    public bool IsVersionsTab => SelectedDetailTab.Equals("versions", StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private void SelectTab(string tab)
    {
        SelectedDetailVersion = null;
        OnPropertyChanged(nameof(IsVersionDetailActive));
        SelectedDetailTab = tab;
    }

    public string PlatformFilterButtonText
    {
        get
        {
            var selected = PlatformFilterItems.Where(p => p.IsSelected).Select(p => p.Name).ToList();
            if (selected.Count == 0 || selected.Count == PlatformFilterItems.Count)
                return "All platforms";
            if (selected.Count == 1)
                return selected[0];
            return $"Platforms ({selected.Count})";
        }
    }

    public bool IsAllPlatformsSelected => PlatformFilterItems.Count == 0 || PlatformFilterItems.All(p => !p.IsSelected) || PlatformFilterItems.All(p => p.IsSelected);

    [RelayCommand]
    public void SelectAllPlatforms()
    {
        foreach (var item in PlatformFilterItems)
            item.IsSelected = false;
        OnPropertyChanged(nameof(PlatformFilterButtonText));
        OnPropertyChanged(nameof(IsAllPlatformsSelected));
        CurrentVersionPage = 1;
        RefreshPagination();
    }

    [RelayCommand]
    public void OpenGalleryModal(ModrinthGalleryItem? item)
    {
        if (item == null) return;
        item.LoadImage();
        ActiveGalleryModalItem = item;
        GalleryZoom = 1.0;
        OnPropertyChanged(nameof(IsGalleryModalOpen));
    }

    [RelayCommand]
    public void CloseGalleryModal()
    {
        ActiveGalleryModalItem = null;
        OnPropertyChanged(nameof(IsGalleryModalOpen));
    }

    [RelayCommand]
    public void GalleryZoomIn()
    {
        GalleryZoom = Math.Min(4.0, Math.Round(GalleryZoom + 0.25, 2));
    }

    [RelayCommand]
    public void GalleryZoomOut()
    {
        GalleryZoom = Math.Max(0.25, Math.Round(GalleryZoom - 0.25, 2));
    }

    [RelayCommand]
    public void GalleryZoomReset()
    {
        GalleryZoom = 1.0;
    }

    [RelayCommand]
    public void OpenVersionDetail(ModrinthProjectVersion? version)
    {
        if (version == null) return;
        SourceTabBeforeDetail = SelectedDetailTab;
        SelectedDetailVersion = version;
        OnPropertyChanged(nameof(IsVersionDetailActive));
    }

    [RelayCommand]
    public void CloseVersionDetail()
    {
        SelectedDetailVersion = null;
        OnPropertyChanged(nameof(IsVersionDetailActive));
        if (!string.IsNullOrWhiteSpace(SourceTabBeforeDetail))
        {
            SelectedDetailTab = SourceTabBeforeDetail;
        }
    }

    [RelayCommand]
    public void DownloadVersion(ModrinthProjectVersion? version)
    {
        InstallSelectedVersion(version);
    }

    public int TotalVersionPages
    {
        get
        {
            var count = AllFilteredVersions.Count;
            return Math.Max(1, (int)Math.Ceiling(count / (double)DetailVersionsPageSize));
        }
    }

    public bool HasMultipleVersionPages => TotalVersionPages > 1;
    public bool CanGoNextVersionPage => CurrentVersionPage < TotalVersionPages;
    public bool CanGoPrevVersionPage => CurrentVersionPage > 1;

    private void RefreshPagination()
    {
        if (SelectedVersionForDetails is { } selected && !AllFilteredVersions.Contains(selected))
            SelectedVersionForDetails = ResolveFallbackDetailsVersion();
        OnPropertyChanged(nameof(TotalVersionPages));
        OnPropertyChanged(nameof(HasMultipleVersionPages));
        OnPropertyChanged(nameof(CanGoNextVersionPage));
        OnPropertyChanged(nameof(CanGoPrevVersionPage));
        OnPropertyChanged(nameof(VersionPageItems));
        OnPropertyChanged(nameof(VersionList));
    }

    partial void OnSelectedFilterGameVersionChanged(string value)
    {
        CurrentVersionPage = 1;
        RefreshPagination();
    }

    public void SelectFilterPlatform(string? platform)
    {
        var normalized = string.IsNullOrWhiteSpace(platform) ? "All platforms" : platform;
        if (string.Equals(SelectedFilterPlatform, normalized, StringComparison.OrdinalIgnoreCase))
        {
            SyncPlatformFilterItemsFromSelection(normalized);
            return;
        }
        SelectedFilterPlatform = normalized;
    }

    private void SyncPlatformFilterItemsFromSelection(string value)
    {
        if (_syncingPlatformFilter) return;
        _syncingPlatformFilter = true;
        try
        {
            bool isAll = string.IsNullOrWhiteSpace(value) ||
                         value.Equals("All platforms", StringComparison.OrdinalIgnoreCase);
            foreach (var item in PlatformFilterItems)
            {
                item.IsSelected = !isAll && item.Name.Equals(value, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            _syncingPlatformFilter = false;
        }
        OnPropertyChanged(nameof(PlatformFilterButtonText));
        OnPropertyChanged(nameof(IsAllPlatformsSelected));
    }

    partial void OnSelectedFilterPlatformChanged(string value)
    {
        SyncPlatformFilterItemsFromSelection(value);
        CurrentVersionPage = 1;
        RefreshPagination();
    }

    partial void OnVersionFilterChanged(string value)
    {
        CurrentVersionPage = 1;
        RefreshPagination();
    }

    partial void OnShowAllVersionsChanged(bool value)
    {
        CurrentVersionPage = 1;
        RefreshPagination();
    }

    public List<ModrinthProjectVersion> AllFilteredVersions =>
        CatalogMergeHelper.FilterVersions(
            _allVersions,
            GameVersionFilter,
            SelectedFilterGameVersion,
            ShowAllVersions,
            SelectedVersion,
            PlatformFilterItems,
            SelectedFilterPlatform,
            VersionFilter);

    public List<ModrinthProjectVersion> VersionList =>
        CatalogMergeHelper.GetPagedVersions(SortDetailVersions(AllFilteredVersions).ToList(), CurrentVersionPage, DetailVersionsPageSize);

    public List<PaginationPageItem> VersionPageItems =>
        CatalogMergeHelper.BuildVersionPageItems(TotalVersionPages, CurrentVersionPage);

    [RelayCommand]
    public void GoToVersionPage(int page)
    {
        if (page < 1 || page > TotalVersionPages || page == CurrentVersionPage) return;
        CurrentVersionPage = page;
        RefreshPagination();
    }

    [RelayCommand]
    public void NextVersionPage()
    {
        if (CanGoNextVersionPage)
            GoToVersionPage(CurrentVersionPage + 1);
    }

    [RelayCommand]
    public void PrevVersionPage()
    {
        if (CanGoPrevVersionPage)
            GoToVersionPage(CurrentVersionPage - 1);
    }

    partial void OnSelectedProjectChanged(ModrinthProjectItemViewModel? value)
    {
        if (_prevSelectedProject != null && _selectedProjectPropChanged != null)
        {
            _prevSelectedProject.PropertyChanged -= _selectedProjectPropChanged;
        }
        _prevSelectedProject = value;
        IsDetailsInstallButtonHovered = false;
        if (value != null)
        {
            _selectedProjectPropChanged = (s, e) =>
            {
                if (e.PropertyName is nameof(ModrinthProjectItemViewModel.IsInstalling)
                    or nameof(ModrinthProjectItemViewModel.IsInstalled)
                    or nameof(ModrinthProjectItemViewModel.InstalledVersion))
                {
                    OnPropertyChanged(nameof(ReinstallText));
                }
            };
            value.PropertyChanged += _selectedProjectPropChanged;
        }

        OnPropertyChanged(nameof(IsDetailsOpen));
        OnPropertyChanged(nameof(WeatherContextKey));
        OnPropertyChanged(nameof(DetailsProject));
        OnPropertyChanged(nameof(InstallButtonVisible));
        OnPropertyChanged(nameof(ReinstallText));
        SelectedVersionForDetails = null;
        _allVersions.Clear();
        FullProject = null;
        RefreshPagination();
        SelectedCompatibilityVersion = TargetInstance?.Version ?? "";
        if (value != null) UpdateInstalledFlags();
        if (value != null && !_isLoadingByProjectId) _ = LoadFullProjectAsync(value);
        else if (value == null) FullProject = null;
        OnProjectSelectedChanged?.Invoke(value);
    }

    [RelayCommand]
    private void OpenProjectPage(ModrinthProjectItemViewModel project)
    {
        SelectedProject = project;
    }

    internal void OpenProjectVersionsForSelection(ModrinthProjectItemViewModel project)
    {
        if (project == null) return;
        if (SelectedProject != project)
            OpenProjectPage(project);
        SelectTab("versions");
    }

    [RelayCommand]
    internal void CloseDetails()
    {
        try { _fullProjectCts?.Cancel(); _fullProjectCts?.Dispose(); _fullProjectCts = null; } catch { }
        FullProjectBusy = false;
        _allVersions.Clear();
        PlatformFilterItems.Clear();
        SelectedDetailVersion = null;
        SelectedVersionForDetails = null;
        ActiveGalleryModalItem = null;
        SelectedCompatibilityVersion = "";
        SelectedProject = null;
        FullProject = null;
        HeaderImage = null;
        PendingDelete = null;
    }

    private ModrinthProjectVersion? ResolveFallbackDetailsVersion(bool preferInstalled = false)
    {
        var filtered = AllFilteredVersions;
        if (filtered.Count == 0)
            return null;

        if (preferInstalled && SelectedProject != null && !string.IsNullOrWhiteSpace(SelectedProject.InstalledVersion))
        {
            var matchingInstalled = filtered.FirstOrDefault(v =>
                string.Equals(v.VersionNumber, SelectedProject.InstalledVersion, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v.Id, SelectedProject.InstalledVersion, StringComparison.OrdinalIgnoreCase));
            if (matchingInstalled != null)
                return matchingInstalled;
        }

        return filtered[0];
    }

    [RelayCommand]
    private void OpenExternal(ModrinthProjectItemViewModel? project)
    {
        CatalogDownloadHelper.OpenUrlExternal(project?.ProjectUrl, $"Failed to open project page for {project?.Title}");
    }

    [RelayCommand]
    private void OpenLink(string? linkType)
    {
        if (FullProject == null) return;
        var url = linkType?.ToLowerInvariant() switch
        {
            "source" => FullProject.SourceUrl,
            "issues" => FullProject.IssuesUrl,
            "wiki" => FullProject.WikiUrl,
            "discord" => FullProject.DiscordUrl,
            _ => ""
        };
        CatalogDownloadHelper.OpenUrlExternal(url, $"Failed to open link: {url}");
    }

    private void OnPlatformFilterSelectionChanged()
    {
        if (_syncingPlatformFilter) return;
        OnPropertyChanged(nameof(PlatformFilterButtonText));
        OnPropertyChanged(nameof(IsAllPlatformsSelected));
        CurrentVersionPage = 1;
        RefreshPagination();
    }

    private void ApplyLoadedProjectImmediate(ModrinthFullProject? project)
    {
        FullProject = project;
        HeaderImage = null;
        OnPropertyChanged(nameof(CleanBody));
        OnPropertyChanged(nameof(GalleryItems));
        OnPropertyChanged(nameof(HasGalleryItems));
    }

    private void ApplyLoadedVersionFilters(CatalogProjectDetailsHelper.LoadedFilterMetadata filters)
    {
        FilterGameVersions = filters.FilterGameVersions;
        FilterPlatforms = filters.FilterPlatforms;
        SelectedFilterGameVersion = "All versions";
        SelectedFilterPlatform = filters.SelectedFilterPlatform;
        OnPropertyChanged(nameof(PlatformFilterButtonText));
        OnPropertyChanged(nameof(IsAllPlatformsSelected));

        CurrentVersionPage = 1;
        RefreshPagination();
        OnPropertyChanged(nameof(CompatibilityVersions));

        if (TargetInstance == null && EffectiveLoaderFacets.Length > 0)
        {
            var loaders = EffectiveLoaderFacets.Select(ModrinthProjectVersion.FormatPlatformName).ToArray();
            foreach (var item in PlatformFilterItems)
                item.IsSelected = loaders.Contains(item.Name, StringComparer.OrdinalIgnoreCase);
            if (!PlatformFilterItems.Any(item => item.IsSelected))
                SelectedFilterPlatform = loaders[0];
            RefreshPagination();
        }

        // Table sorting must not change the default version offered for installation.
        SelectedVersionForDetails ??= AllFilteredVersions.FirstOrDefault();
    }

    private async Task LoadFullProjectAsync(ModrinthProjectItemViewModel project)
    {
        _fullProjectCts?.Cancel();
        _fullProjectCts?.Dispose();
        _fullProjectCts = new CancellationTokenSource();
        var token = _fullProjectCts.Token;

        FullProjectBusy = true;
        try
        {
            if (project.Origin is { } origin)
            {
                _allVersions = [];
                RefreshPagination();
                var full = new ModrinthFullProject
                {
                    Id = project.ProjectId, Title = project.Title, Description = project.Description, Body = project.Description,
                    Author = project.Author, GameVersions = project.GameVersions, Loaders = project.Loaders,
                    DateModified = project.Updated, Downloads = project.Downloads, IconUrl = project.IconUrl,
                    ProjectType = project.ProjectType, Source = project.Source, SourceUrl = origin.ProjectUrl
                };
                ApplyLoadedProjectImmediate(full);
                var versions = await Providers.VersionsAsync(CatalogFirstPageCache.Snapshot(project), token);
                if (token.IsCancellationRequested || !Providers.Active(origin) || SelectedProject != project) return;
                _allVersions = full.Versions = versions;
                CatalogProjectDetailsHelper.PopulateVersionAndPlatformFilters(versions, full, GameVersionFilter,
                    PlatformFilterItems, TargetInstance?.Version, TargetInstance?.LoaderType, OnPlatformFilterSelectionChanged,
                    out var games, out var platforms, out var platform);
                if (TargetInstance == null)
                    CatalogProjectDetailsHelper.SelectMatchingGameVersions(GameVersionFilter, BrowserVersionFilter.SelectedVersions);
                ApplyLoadedVersionFilters(new(games, platforms, platform));
                return;
            }
            if (project.Source == ContentSource.CurseForge)
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                var (_, versions, filters) = await CatalogProjectDetailsHelper.LoadCurseForgeDetailsAsync(
                    project.ProjectId,
                    apiKey,
                    GameVersionFilter,
                    PlatformFilterItems,
                    ApplyLoadedProjectImmediate,
                    OnPlatformFilterSelectionChanged,
                    () => token.IsCancellationRequested,
                    token,
                    autoSelectGameVersions: TargetInstance == null ? BrowserVersionFilter.SelectedVersions : null);

                if (token.IsCancellationRequested || SelectedProject != project)
                    return;

                _allVersions = versions;
                if (filters != null)
                    ApplyLoadedVersionFilters(filters);
                return;
            }

            var (_, mrVersions, mrFilters) = await CatalogProjectDetailsHelper.LoadModrinthDetailsAsync(
                project,
                GameVersionFilter,
                PlatformFilterItems,
                IsGalleryTab,
                autoSelectGameVersion: TargetInstance?.Version,
                autoSelectLoaderType: TargetInstance?.LoaderType,
                ApplyLoadedProjectImmediate,
                () =>
                {
                    SelectedDetailVersion = null;
                    OnPropertyChanged(nameof(IsVersionDetailActive));
                },
                OnPlatformFilterSelectionChanged,
                () => HeaderImage,
                bmp => HeaderImage = bmp,
                () => FullProject,
                () => token.IsCancellationRequested,
                token,
                autoSelectGameVersions: TargetInstance == null ? BrowserVersionFilter.SelectedVersions : null);

            if (token.IsCancellationRequested || SelectedProject != project)
                return;

            _allVersions = mrVersions;
            if (mrFilters != null)
                ApplyLoadedVersionFilters(mrFilters);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Benign cancellation when switching selected project or leaving details view.
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to load full project for {project.Title}", ex);
        }
        finally
        {
            if (!token.IsCancellationRequested) FullProjectBusy = false;
        }
    }
}
