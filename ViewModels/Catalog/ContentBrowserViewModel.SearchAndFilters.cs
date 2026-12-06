using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ContentBrowserViewModel
{
    public ObservableCollection<BrowserTag> AvailableTags { get; } = new();
    public ObservableCollection<string> AvailableWorlds { get; } = new();

    [ObservableProperty]
    private TagFilterViewModel _browserTagFilter = new();

    private ContentType _initialType = ContentType.Mod;

    [ObservableProperty]
    private ContentType _selectedContentType = ContentType.Mod;

    public bool IsDataPackSelected => SelectedContentType == ContentType.DataPack;

    [ObservableProperty]
    private ContentSource _selectedSource = ContentSource.Modrinth;

    public bool IsAllSource => SelectedSource == ContentSource.All;
    public bool IsModrinthSource => SelectedSource == ContentSource.Modrinth;
    public bool IsCurseForgeSource => SelectedSource == ContentSource.CurseForge;
    public string SourceButtonText => SelectedSource switch
    {
        ContentSource.All => L10n.T("source_all"),
        ContentSource.CurseForge => "CurseForge",
        _ => "Modrinth"
    };

    public SourceFilterViewModel BrowserSourceFilter { get; }
    public CategoryFilterViewModel CategoryFilter { get; } = new();
    public SortFilterViewModel BrowserSortFilter { get; } = new();

    private ContentSortOption _selectedSort = ContentSortOption.Relevance;
    public ContentSortOption SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (_selectedSort == value) return;
            _selectedSort = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedSortDisplay));
            _ = ReloadAsync();
        }
    }

    [ObservableProperty]
    private string _selectedSortDisplay = "Relevance";

    [ObservableProperty]
    private string _searchQuery = "";

    [ObservableProperty]
    private string _selectedWorld = "";

    private CancellationTokenSource? _searchCts;
    private int _searchGeneration;

    public IReadOnlyList<string> SortOptions => new[] { "Relevance", "Downloads", "Newest", "Recently Updated" };

    [RelayCommand]
    public void SelectSource(string source)
    {
        var newSource = source?.ToLowerInvariant() switch
        {
            "all" or "both" => ContentSource.All,
            "curseforge" => ContentSource.CurseForge,
            _ => ContentSource.Modrinth
        };

        if (SelectedSource == newSource) return;
        SelectedSource = newSource;
        BrowserSourceFilter?.SetSource(newSource);
        OnPropertyChanged(nameof(IsAllSource));
        OnPropertyChanged(nameof(IsModrinthSource));
        OnPropertyChanged(nameof(IsCurseForgeSource));
        OnPropertyChanged(nameof(SourceButtonText));
        _ = ReloadAsync();
    }

    partial void OnSearchQueryChanged(string value)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;
        _ = DebouncedSearchAsync(token);
    }

    private async Task DebouncedSearchAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(350, token);
            if (token.IsCancellationRequested) return;
            await ReloadAsync(token);
        }
        catch (OperationCanceledException) { }
    }

    partial void OnSelectedWorldChanged(string value)
    {
        if (SelectedContentType == ContentType.DataPack)
            UpdateInstalledFlags();
    }

    public void RefreshWorlds()
    {
        var saves = Path.Combine(_instancePath, "saves");
        AvailableWorlds.Clear();
        if (Directory.Exists(saves))
        {
            foreach (var dir in Directory.GetDirectories(saves))
            {
                var name = Path.GetFileName(dir);
                if (File.Exists(Path.Combine(dir, "level.dat")))
                    AvailableWorlds.Add(name);
            }
        }
        if (AvailableWorlds.Count > 0 && string.IsNullOrWhiteSpace(SelectedWorld))
            SelectedWorld = AvailableWorlds[0];
        OnPropertyChanged(nameof(IsDataPackSelected));
    }

    [RelayCommand]
    private void SelectWorld(string? world)
    {
        if (!string.IsNullOrWhiteSpace(world))
            SelectedWorld = world;
    }

    partial void OnSelectedContentTypeChanged(ContentType value)
    {
        UpdateAvailableTags();
        UpdateAvailableTagFilter();
        OnPropertyChanged(nameof(IsDataPackSelected));
        _ = ReloadAsync();
    }

    partial void OnSelectedSortDisplayChanged(string value)
    {
        var mapped = value switch
        {
            "Downloads" => ContentSortOption.Downloads,
            "Newest" => ContentSortOption.Newest,
            "Recently Updated" => ContentSortOption.RecentlyUpdated,
            _ => ContentSortOption.Relevance
        };
        if (_selectedSort != mapped)
        {
            _selectedSort = mapped;
            OnPropertyChanged(nameof(SelectedSort));
            _ = ReloadAsync();
        }
    }

    public void SetContentType(ContentType type)
    {
        if (type == ContentType.Mod && !HasModsSupport) type = ContentType.ResourcePack;
        if (type == ContentType.Shader && !HasShaderSupport) type = ContentType.ResourcePack;
        SelectedContentType = type;
        UpdateAvailableTagFilter();
        CategoryFilter.SetSingleType(type);
    }

    private void UpdateAvailableTagFilter()
    {
        var tags = SelectedContentType switch
        {
            ContentType.Mod => new[] { "All", "adventure", "magic", "technology", "utility", "library", "optimization", "worldgen", "equipment" },
            ContentType.ResourcePack => new[] { "All", "16x", "32x", "48x", "64x", "128x", "256x", "512x+", "8x-", "realistic", "themed", "vanilla-like", "simplistic", "tweaks", "utility", "decoration" },
            ContentType.Shader => new[] { "All", "realistic", "fantasy", "vanilla", "vibrant", "soft", "performance" },
            ContentType.DataPack => new[] { "All", "utility", "adventure", "magic", "game-mechanics", "mobs", "optimization" },
            _ => new[] { "All" }
        };
        BrowserTagFilter.SetOptions(tags, "All");
    }

    private List<string> GetActiveCategoryTags()
    {
        var tag = BrowserTagFilter.SelectedTag;
        if (!string.IsNullOrWhiteSpace(tag) && !tag.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            return new List<string> { tag };
        }
        return new List<string>();
    }

    private void UpdateAvailableTags()
    {
        AvailableTags.Clear();
        AvailableTags.Add(new BrowserTag { Name = "All", IsReset = true, IsSelected = true });
        var tags = SelectedContentType switch
        {
            ContentType.Mod => new[] { "adventure", "magic", "technology", "utility", "library", "optimization", "worldgen", "equipment" },
            ContentType.ResourcePack => new[] { "16x", "32x", "48x", "64x", "128x", "256x", "512x+", "8x-", "realistic", "themed", "vanilla-like", "simplistic", "tweaks", "utility", "decoration" },
            ContentType.Shader => new[] { "realistic", "fantasy", "vanilla", "vibrant", "soft", "performance" },
            ContentType.DataPack => new[] { "utility", "adventure", "magic", "game-mechanics", "mobs", "optimization" },
            _ => Array.Empty<string>()
        };
        foreach (var t in tags) AvailableTags.Add(new BrowserTag { Name = t });
    }

    private void UpdateResetTagState()
    {
        var allTag = AvailableTags.FirstOrDefault(t => t.IsReset);
        if (allTag != null)
        {
            bool anyOtherSelected = AvailableTags.Any(t => !t.IsReset && t.IsSelected);
            allTag.IsSelected = !anyOtherSelected;
        }
    }

    [RelayCommand]
    private void ApplyTag(BrowserTag? tag)
    {
        if (tag == null) return;
        if (tag.IsReset)
        {
            var changed = false;
            foreach (var t in AvailableTags)
            {
                if (!t.IsReset && t.IsSelected)
                {
                    t.IsSelected = false;
                    changed = true;
                }
            }
            tag.IsSelected = true;
            if (changed) _ = ReloadAsync();
            return;
        }
        tag.IsSelected = !tag.IsSelected;
        UpdateResetTagState();
        _ = ReloadAsync();
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchQuery = "";
    }

    [RelayCommand]
    private void ClearFilters()
    {
        ResetFilters();
    }

    [RelayCommand]
    private void ResetFilters()
    {
        CatalogFirstPageCache.Clear();
        _searchCts?.Cancel();
        SearchQuery = "";
        BrowserTagFilter.SetSelected("All", notifyEvent: false);
        foreach (var t in AvailableTags) t.IsSelected = t.IsReset;
        SelectedSort = ContentSortOption.Relevance;
        SelectedSortDisplay = "Relevance";
        BrowserSortFilter.SelectedSort = "Relevance";
        CategoryFilter.PopulateItems(_initialType, HasModsSupport, HasShaderSupport);
        SelectedContentType = _initialType;
        _ = ReloadAsync(bypassCache: true);
    }

    [RelayCommand]
    private void SelectSort(string sort)
    {
        SelectedSort = sort switch
        {
            "Downloads" => ContentSortOption.Downloads,
            "Newest" => ContentSortOption.Newest,
            "Recently Updated" => ContentSortOption.RecentlyUpdated,
            _ => ContentSortOption.Relevance
        };
    }

    [RelayCommand]
    private Task Search()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        return ReloadAsync(_searchCts.Token);
    }

    private string BuildFirstPageCacheKey(IReadOnlyList<ContentType> selectedTypes, IReadOnlyList<string> categoryTags)
    {
        var types = string.Join(",", selectedTypes);
        var tags = string.Join(",", categoryTags);
        return $"cb|{_instancePath}|{SelectedSource}|{SelectedContentType}|{types}|{SelectedSort}|{SearchQuery.Trim()}|{tags}";
    }

    private void ReplaceResults(IEnumerable<ModrinthProjectItemViewModel> items)
    {
        foreach (var r in Results) { try { r.Dispose(); } catch { } }
        Results.Clear();
        foreach (var item in items)
            Results.Add(item);
        OnPropertyChanged(nameof(IsInitialLoading));
        OnPropertyChanged(nameof(IsEmpty));
    }

    public async Task ReloadAsync(CancellationToken token = default, bool bypassCache = false)
    {
        var gen = Interlocked.Increment(ref _searchGeneration);
        var selectedTypesPre = CategoryFilter.SelectedTypes;
        if (selectedTypesPre.Count == 0)
            selectedTypesPre = new[] { SelectedContentType };
        var categoryTagsPre = GetActiveCategoryTags();
        var cacheKey = BuildFirstPageCacheKey(selectedTypesPre, categoryTagsPre);

        if (!bypassCache && CatalogFirstPageCache.TryGet(cacheKey, out var cached) && cached != null)
        {
            var restored = CatalogFirstPageCache.MaterializeCards(cached);
            ReplaceResults(restored);
            _totalHits = cached.TotalHits;
            _offset = cached.NextOffset;
            StatusText = cached.StatusText;
            IsBusy = false;
            UpdateInstalledFlags();
            foreach (var p in Results) LoadIcon(p, gen);
            OnPropertyChanged(nameof(IsInitialLoading));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(HasMore));
            return;
        }

        ReplaceResults(Array.Empty<ModrinthProjectItemViewModel>());
        IsBusy = true;
        StatusText = "";
        _offset = 0;
        _totalHits = 0;
        try
        {
            var selectedTypes = selectedTypesPre;
            var loaders = selectedTypes.Contains(ContentType.Mod) ? CatalogMergeHelper.MapLoaders(_loaderType) : Array.Empty<string>();
            var categoryTags = categoryTagsPre;
            var projectTypes = selectedTypes.Select(t => t.ModrinthProjectType()).Distinct().ToList();
            var sortIndex = CatalogMergeHelper.MapSortToModrinth(SelectedSort);

            if (SelectedSource == ContentSource.All)
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                var sortName = SelectedSort.ToString();
                var cfHits = new List<ModrinthProjectItemViewModel>();
                int cfTotal = 0;

                foreach (var ct in selectedTypes)
                {
                    var projType = ct.ModrinthProjectType();
                    var ldr = ct == ContentType.Mod ? _loaderType : null;
                    var res = await CurseForgeApiService.SearchProjectsAsync(
                        SearchQuery,
                        projType,
                        _gameVersion,
                        ldr,
                        0,
                        PageSize,
                        sortName,
                        apiKey,
                        token);

                    if (token.IsCancellationRequested || gen != _searchGeneration) return;
                    if (res != null)
                    {
                        cfTotal += res.TotalHits;
                        cfHits.AddRange(res.Hits);
                    }
                }

                if (categoryTags.Count > 0)
                {
                    cfHits = cfHits.Where(p => CatalogMergeHelper.MatchesCurseForgeCategory(p, categoryTags)).ToList();
                }

                var mrPage = await ModrinthApiService.SearchAsync(SearchQuery, _gameVersion, loaders, projectTypes, sortIndex, categoryTags, 0, PageSize, token);

                if (token.IsCancellationRequested || gen != _searchGeneration) return;

                var merged = CatalogMergeHelper.MergeProjectResults(mrPage?.Hits, cfHits, SelectedSort);
                _totalHits = (mrPage?.TotalHits ?? 0) + cfTotal;
                _offset = merged.Count;

                foreach (var p in merged.Take(PageSize))
                {
                    Results.Add(p);
                    LoadIcon(p, gen);
                }
                UpdateInstalledFlags();
                StatusText = Results.Count == 0
                    ? string.Format(L10n.T("cb_status_none"), "content")
                    : "";
                CatalogFirstPageCache.Set(cacheKey, Results, _totalHits, StatusText);
                return;
            }

            if (SelectedSource == ContentSource.CurseForge || (selectedTypes.Count == 1 && selectedTypes[0] == ContentType.World))
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                var sortName = SelectedSort.ToString();
                var hits = new List<ModrinthProjectItemViewModel>();
                int totalCount = 0;

                foreach (var ct in selectedTypes)
                {
                    var projType = ct.ModrinthProjectType();
                    var ldr = ct == ContentType.Mod ? _loaderType : null;
                    var res = await CurseForgeApiService.SearchProjectsAsync(
                        SearchQuery,
                        projType,
                        _gameVersion,
                        ldr,
                        0,
                        PageSize,
                        sortName,
                        apiKey,
                        token);

                    if (token.IsCancellationRequested || gen != _searchGeneration) return;
                    if (res != null)
                    {
                        totalCount += res.TotalHits;
                        hits.AddRange(res.Hits);
                    }
                }

                if (categoryTags.Count > 0)
                {
                    hits = hits.Where(p => CatalogMergeHelper.MatchesCurseForgeCategory(p, categoryTags)).ToList();
                    totalCount = hits.Count;
                }

                _totalHits = totalCount;
                _offset = hits.Count;
                foreach (var p in hits.Take(PageSize))
                {
                    Results.Add(p);
                    LoadIcon(p, gen);
                }
                UpdateInstalledFlags();
                StatusText = Results.Count == 0
                    ? string.Format(L10n.T("cb_status_none"), "content")
                    : "";
                CatalogFirstPageCache.Set(cacheKey, Results, _totalHits, StatusText);
                return;
            }

            var page = await ModrinthApiService.SearchAsync(SearchQuery, _gameVersion, loaders, projectTypes, sortIndex, categoryTags, 0, PageSize, token);

            if (token.IsCancellationRequested || gen != _searchGeneration) return;

            if (page == null)
            {
                StatusText = L10n.T("mp_status_unreachable");
                return;
            }
            _totalHits = page.TotalHits;
            _offset = page.Limit;
            foreach (var p in page.Hits)
            {
                Results.Add(p);
                LoadIcon(p, gen);
            }
            UpdateInstalledFlags();
            StatusText = page.TotalHits == 0
                ? string.Format(L10n.T("cb_status_none"), "content")
                : "";
            CatalogFirstPageCache.Set(cacheKey, Results, _totalHits, StatusText);
        }
        catch (OperationCanceledException)
        {
            // Ignored when superseded by newer search
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && gen == _searchGeneration)
            {
                LauncherLog.Error("Content search failed", ex);
                StatusText = string.Format(L10n.T("mp_status_failed"), ex.Message);
            }
        }
        finally
        {
            if (gen == _searchGeneration)
            {
                IsBusy = false;
                OnPropertyChanged(nameof(IsInitialLoading));
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(HasMore));
            }
        }
    }

    public async Task LoadMoreAsync()
    {
        if (IsBusy || IsLoadingMore || !HasMore) return;
        IsLoadingMore = true;
        var gen = _searchGeneration;
        try
        {
            var selectedTypes = CategoryFilter.SelectedTypes;
            if (selectedTypes.Count == 0)
                selectedTypes = new[] { SelectedContentType };

            var loaders = selectedTypes.Contains(ContentType.Mod) ? CatalogMergeHelper.MapLoaders(_loaderType) : Array.Empty<string>();
            var categoryTags = GetActiveCategoryTags();
            var projectTypes = selectedTypes.Select(t => t.ModrinthProjectType()).Distinct().ToList();
            var sortIndex = CatalogMergeHelper.MapSortToModrinth(SelectedSort);

            if (SelectedSource == ContentSource.All)
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                var sortName = SelectedSort.ToString();
                var cfHits = new List<ModrinthProjectItemViewModel>();

                foreach (var ct in selectedTypes)
                {
                    var projType = ct.ModrinthProjectType();
                    var ldr = ct == ContentType.Mod ? _loaderType : null;
                    var res = await CurseForgeApiService.SearchProjectsAsync(
                        SearchQuery,
                        projType,
                        _gameVersion,
                        ldr,
                        _offset / 2,
                        PageSize,
                        sortName,
                        apiKey);

                    if (res != null && gen == _searchGeneration)
                    {
                        cfHits.AddRange(res.Hits);
                    }
                }

                var mrPage = await ModrinthApiService.SearchAsync(SearchQuery, _gameVersion, loaders, projectTypes, sortIndex, categoryTags, _offset / 2, PageSize);

                if (gen != _searchGeneration) return;

                var merged = CatalogMergeHelper.MergeProjectResults(mrPage?.Hits, cfHits, SelectedSort);
                if (merged.Count == 0)
                {
                    _offset = _totalHits;
                }
                else
                {
                    _offset += merged.Count;
                    CatalogMergeHelper.AppendDeduplicatedMergedResults(Results, merged, p => LoadIcon(p, gen));
                    UpdateInstalledFlags();
                }
                return;
            }

            if (SelectedSource == ContentSource.CurseForge || (selectedTypes.Count == 1 && selectedTypes[0] == ContentType.World))
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                var sortName = SelectedSort.ToString();
                var hits = new List<ModrinthProjectItemViewModel>();

                foreach (var ct in selectedTypes)
                {
                    var projType = ct.ModrinthProjectType();
                    var ldr = ct == ContentType.Mod ? _loaderType : null;
                    var res = await CurseForgeApiService.SearchProjectsAsync(
                        SearchQuery,
                        projType,
                        _gameVersion,
                        ldr,
                        _offset,
                        PageSize,
                        sortName,
                        apiKey);

                    if (res != null && gen == _searchGeneration)
                    {
                        hits.AddRange(res.Hits);
                    }
                }

                if (hits.Count == 0)
                {
                    _offset = _totalHits;
                }
                else
                {
                    _offset += hits.Count;
                    CatalogMergeHelper.AppendDistinctById(Results, hits, p => LoadIcon(p, gen));
                    UpdateInstalledFlags();
                }
                return;
            }

            var page = await ModrinthApiService.SearchAsync(SearchQuery, _gameVersion, loaders, projectTypes, sortIndex, categoryTags, _offset, PageSize);
            if (page != null && gen == _searchGeneration)
            {
                if (page.Hits.Count == 0)
                {
                    _offset = _totalHits;
                }
                else
                {
                    _offset += page.Limit;
                    _totalHits = page.TotalHits;
                    CatalogMergeHelper.AppendDistinctById(Results, page.Hits, p => LoadIcon(p, gen));
                    UpdateInstalledFlags();
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Content load-more failed", ex);
        }
        finally
        {
            if (gen == _searchGeneration)
            {
                IsLoadingMore = false;
                OnPropertyChanged(nameof(HasMore));
            }
        }
    }

    private void LoadIcon(ModrinthProjectItemViewModel project, int generation)
    {
        if (_disposed || string.IsNullOrWhiteSpace(project.IconUrl) || project.HasIcon) return;
        _ = LoadIconAsync(project, generation);
    }

    private async Task LoadIconAsync(ModrinthProjectItemViewModel project, int generation)
    {
        try
        {
            var bytes = await ModrinthApiService.GetIconAsync(project.IconUrl);
            if (!_disposed && generation == _searchGeneration)
                project.SetIcon(bytes);
        }
        catch { }
    }
}
