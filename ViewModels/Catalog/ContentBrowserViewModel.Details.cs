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

public partial class ContentBrowserViewModel
{
    private const int DetailVersionsPageSize = 15;

    [ObservableProperty]
    private ModrinthProjectItemViewModel? _selectedProject;

    public bool IsDetailsOpen => SelectedProject != null;

    /// <summary>Read-only surface the details overlay binds against.</summary>
    public ModrinthProjectItemViewModel? DetailsProject => SelectedProject;

    public bool InstallButtonVisible => SelectedProject != null;

    [ObservableProperty]
    private ModrinthFullProject? _fullProject;

    partial void OnFullProjectChanging(ModrinthFullProject? value)
    {
        var oldProject = _fullProject;
        var oldHeader = HeaderImage;
        if (oldHeader != null)
            HeaderImage = null;
        if (oldProject != null || oldHeader != null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { oldProject?.Dispose(); } catch { }
                try { oldHeader?.Dispose(); } catch { }
                try { SkiaSharp.SKGraphics.PurgeAllCaches(); } catch { }
            }, DispatcherPriority.Background);
        }
    }

    [ObservableProperty]
    private Bitmap? _headerImage;

    public IReadOnlyList<ModrinthGalleryItem> GalleryItems =>
        FullProject?.Gallery ?? (IReadOnlyList<ModrinthGalleryItem>)Array.Empty<ModrinthGalleryItem>();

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

    [ObservableProperty]
    private bool _isVersionSelectorOpen;

    [ObservableProperty]
    private ModrinthProjectVersion? _selectedVersionToInstall;

    /// <summary>Version row currently selected in the Versions tab.</summary>
    [ObservableProperty]
    private ModrinthProjectVersion? _selectedVersionForDetails;

    public ModrinthFullProject? VersionSelectorProject => FullProject;

    private List<ModrinthProjectVersion> _allVersions = new();
    private CancellationTokenSource? _fullProjectCts;
    private bool _isLoadingByProjectId;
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
            _gameVersion,
            pinContextVersionFirst: true);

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

        if (FullProject?.Gallery != null)
        {
            if (IsGalleryTab)
            {
                foreach (var g in FullProject.Gallery)
                    g.LoadImage();
            }
            else
            {
                foreach (var g in FullProject.Gallery)
                    g.StopAnimation();
            }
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

    public static List<string> SortGameVersionsDesc(IEnumerable<string>? rawVersions) =>
        CatalogMergeHelper.SortGameVersionsDesc(rawVersions);

    [RelayCommand]
    public void OpenGalleryModal(ModrinthGalleryItem? item)
    {
        if (item == null) return;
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

    partial void OnSelectedFilterPlatformChanged(string value)
    {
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
            _gameVersion,
            PlatformFilterItems,
            SelectedFilterPlatform,
            VersionFilter);

    public List<ModrinthProjectVersion> VersionList =>
        CatalogMergeHelper.GetPagedVersions(AllFilteredVersions, CurrentVersionPage, DetailVersionsPageSize);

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
        if (value != null)
        {
            _selectedProjectPropChanged = (s, e) =>
            {
                if (e.PropertyName is nameof(ModrinthProjectItemViewModel.IsInstalling) or nameof(ModrinthProjectItemViewModel.IsInstalled))
                {
                    OnPropertyChanged(nameof(ReinstallText));
                }
            };
            value.PropertyChanged += _selectedProjectPropChanged;
        }

        OnPropertyChanged(nameof(IsDetailsOpen));
        OnPropertyChanged(nameof(DetailsProject));
        OnPropertyChanged(nameof(InstallButtonVisible));
        OnPropertyChanged(nameof(ReinstallText));
        SelectedVersionForDetails = null;
        SelectedCompatibilityVersion = _gameVersion;
        if (value != null && !_isLoadingByProjectId) _ = LoadFullProjectAsync(value);
        else if (value == null) FullProject = null;
        OnProjectSelectedChanged?.Invoke(value);
    }

    [RelayCommand]
    private void CloseVersionSelector()
    {
        IsVersionSelectorOpen = false;
        SelectedVersionToInstall = null;
    }

    [RelayCommand]
    private void OpenProjectPage(ModrinthProjectItemViewModel project)
    {
        SelectedProject = project;
    }

    /// <summary>Opens the full project details page by Modrinth project ID (used by installed-content double-click).</summary>
    public async Task OpenProjectByIdAsync(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return;
        try
        {
            FullProjectBusy = true;
            var full = await ModrinthApiService.GetFullProjectAsync(projectId);
            if (full == null) return;

            var project = new ModrinthProjectItemViewModel
            {
                ProjectId = full.Id,
                Title = full.Title,
                Description = full.Description,
                Slug = full.Slug,
                Author = full.Author,
                Downloads = full.Downloads,
                IconUrl = full.IconUrl,
                GameVersions = full.GameVersions,
                Loaders = full.Loaders,
                Categories = full.Categories,
                ProjectType = full.ProjectType,
                Updated = full.DateModified,
                IsInstalled = true
            };
            if (!string.IsNullOrWhiteSpace(full.IconUrl))
                _ = LoadIconAsync(project);

            _isLoadingByProjectId = true;
            SelectedProject = project;
            _isLoadingByProjectId = false;
            FullProject = full;
            OnPropertyChanged(nameof(CleanBody));
            _allVersions = await ModrinthApiService.GetProjectVersionsAsync(projectId);
            var memberMap = full?.TeamMembers?.Where(m => !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.Username))
                                              .ToDictionary(m => m.Id, m => m.Username) ?? new Dictionary<string, string>();
            foreach (var v in _allVersions)
            {
                if (!string.IsNullOrWhiteSpace(v.AuthorId) && memberMap.TryGetValue(v.AuthorId, out var uname))
                    v.AuthorName = uname;
                else
                    v.AuthorName = full?.Author ?? project.Author;
            }

            if (full != null)
            {
                CatalogProjectDetailsHelper.PopulateVersionAndPlatformFilters(
                    _allVersions,
                    full,
                    GameVersionFilter,
                    PlatformFilterItems,
                    autoSelectGameVersion: _gameVersion,
                    autoSelectLoaderType: _loaderType,
                    OnPlatformFilterSelectionChanged,
                    out var filterGameVersions,
                    out var filterPlatforms,
                    out var selectedFilterPlatform);

                FilterGameVersions = filterGameVersions;
                FilterPlatforms = filterPlatforms;
                SelectedFilterPlatform = selectedFilterPlatform;
            }

            OnPropertyChanged(nameof(PlatformFilterButtonText));
            OnPropertyChanged(nameof(IsAllPlatformsSelected));

            SelectedCompatibilityVersion = _gameVersion;
            CurrentVersionPage = 1;
            RefreshPagination();
            OnPropertyChanged(nameof(CompatibilityVersions));

            if (SelectedVersionForDetails == null && VersionList.Count > 0)
                SelectedVersionForDetails = VersionList[0];
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to open project by ID {projectId}", ex);
        }
        finally
        {
            FullProjectBusy = false;
        }
    }

    private async Task LoadIconAsync(ModrinthProjectItemViewModel project)
    {
        if (string.IsNullOrWhiteSpace(project.IconUrl) || project.HasIcon) return;
        var bytes = await ModrinthApiService.GetIconAsync(project.IconUrl);
        project.SetIcon(bytes);
    }

    [RelayCommand]
    private void CloseDetails()
    {
        try { _fullProjectCts?.Cancel(); _fullProjectCts?.Dispose(); _fullProjectCts = null; } catch { }
        _allVersions.Clear();
        PlatformFilterItems.Clear();
        SelectedDetailVersion = null;
        SelectedVersionForDetails = null;
        SelectedVersionToInstall = null;
        ActiveGalleryModalItem = null;
        SelectedProject = null;
        FullProject = null;
        HeaderImage = null;
        PendingDelete = null;
        Views.MainWindow.RequestBackgroundMemoryCleanup();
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

    [RelayCommand]
    private void OpenVersionSelector(ModrinthProjectItemViewModel? project)
    {
        if (project == null) return;
        SelectedProject = project;
        if (FullProject == null || FullProject.Id != project.ProjectId)
            _ = LoadFullProjectAsync(project);
        IsVersionSelectorOpen = true;
    }

    private void OnPlatformFilterSelectionChanged()
    {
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

    private void ApplyLoadedVersionFilters(CatalogProjectDetailsHelper.LoadedFilterMetadata filters, bool resetGameVersionAndCompat)
    {
        FilterGameVersions = filters.FilterGameVersions;
        FilterPlatforms = filters.FilterPlatforms;
        if (resetGameVersionAndCompat)
            SelectedFilterGameVersion = "All versions";
        SelectedFilterPlatform = filters.SelectedFilterPlatform;
        OnPropertyChanged(nameof(PlatformFilterButtonText));
        OnPropertyChanged(nameof(IsAllPlatformsSelected));

        if (!resetGameVersionAndCompat)
            SelectedCompatibilityVersion = _gameVersion;

        CurrentVersionPage = 1;
        RefreshPagination();
        OnPropertyChanged(nameof(VersionSelectorProject));
        OnPropertyChanged(nameof(CompatibilityVersions));

        if (SelectedVersionForDetails == null && VersionList.Count > 0)
            SelectedVersionForDetails = VersionList[0];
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
                    () => _disposed || token.IsCancellationRequested);

                _allVersions = versions;
                if (filters != null)
                    ApplyLoadedVersionFilters(filters, resetGameVersionAndCompat: true);
                return;
            }

            var (_, mrVersions, mrFilters) = await CatalogProjectDetailsHelper.LoadModrinthDetailsAsync(
                project,
                GameVersionFilter,
                PlatformFilterItems,
                IsGalleryTab,
                autoSelectGameVersion: _gameVersion,
                autoSelectLoaderType: _loaderType,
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
                () => _disposed || token.IsCancellationRequested,
                token);

            _allVersions = mrVersions;
            if (mrFilters != null)
                ApplyLoadedVersionFilters(mrFilters, resetGameVersionAndCompat: false);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to load full project for {project.Title}", ex);
        }
        finally
        {
            FullProjectBusy = false;
        }
    }
}
