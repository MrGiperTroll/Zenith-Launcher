using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CmlLib.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ModpacksBrowserViewModel
{
    public ObservableCollection<string> AvailableVersions { get; } = new();
    [ObservableProperty] private ObservableCollection<string> _availableCategories = new();
    [ObservableProperty] private ObservableCollection<string> _availableLoaders = new();
    [ObservableProperty] private ObservableCollection<string> _availableSortOptions = new() { "Relevance", "Downloads", "Newest", "Recently Updated" };

    [ObservableProperty] private string _selectedProjectType = "modpack";

    public bool IsModpacksTab => SelectedProjectType == "modpack";
    public bool IsModsTab => SelectedProjectType == "mod";
    public bool IsResourcePacksTab => SelectedProjectType == "resourcepack";
    public bool IsDataPacksTab => SelectedProjectType == "datapack";
    public bool IsShadersTab => SelectedProjectType == "shader";
    public bool IsServersTab => SelectedProjectType == "plugin";
    public bool IsWorldsTab => SelectedProjectType == "world";

    public string SearchPlaceholder => SelectedProjectType switch
    {
        "mod" => L10n.T("ph_search_mods"),
        "resourcepack" => L10n.T("ph_search_resourcepacks"),
        "datapack" => L10n.T("ph_search_datapacks"),
        "shader" => L10n.T("ph_search_shaders"),
        "plugin" => L10n.T("ph_search_plugins"),
        "world" => L10n.T("ph_search_worlds"),
        _ => L10n.T("ph_search_modpacks")
    };

    public string WeatherContextKey => IsDetailsOpen ? "Catalog:Details" : SelectedProjectType switch
    {
        "mod" => "Catalog:Mods",
        "resourcepack" => "Catalog:ResourcePacks",
        "datapack" => "Catalog:DataPacks",
        "shader" => "Catalog:Shaders",
        "plugin" => "Catalog:Plugins",
        "world" => "Catalog:Worlds",
        _ => "Catalog:Modpacks"
    };

    [ObservableProperty] private string _searchQuery = "";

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
    public GameVersionFilterViewModel BrowserVersionFilter { get; } = new();
    public LoaderFilterViewModel BrowserLoaderFilter { get; } = new();
    public SortFilterViewModel BrowserSortFilter { get; } = new();

    private CancellationTokenSource? _searchCts;
    private int _searchGeneration;
    private int _versionsLoadStarted;

    [ObservableProperty] private string _selectedVersion = "";
    [ObservableProperty] private string _selectedCategory = "";
    [ObservableProperty] private string _selectedLoader = "";
    [ObservableProperty] private string _selectedSort = "Relevance";

    [RelayCommand]
    public void SelectProjectType(string type)
    {
        if (string.IsNullOrWhiteSpace(type)) return;
        var resolved = HasTargetInstance ? ResolveAllowedProjectTypeForTarget(type) : type;
        if (SelectedProjectType == resolved) return;
        SelectedProjectType = resolved;
        OnPropertyChanged(nameof(IsModpacksTab));
        OnPropertyChanged(nameof(IsModsTab));
        OnPropertyChanged(nameof(IsResourcePacksTab));
        OnPropertyChanged(nameof(IsDataPacksTab));
        OnPropertyChanged(nameof(IsShadersTab));
        OnPropertyChanged(nameof(IsServersTab));
        OnPropertyChanged(nameof(IsWorldsTab));
        OnPropertyChanged(nameof(SearchPlaceholder));
        OnPropertyChanged(nameof(WeatherContextKey));
        OnPropertyChanged(nameof(IsTargetDataPackMode));
        if (!_suppressFilterReload)
            _ = Search();
    }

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
        if (_suppressFilterReload) return;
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

    public Task EnsureVersionsLoadedAsync()
    {
        if (Interlocked.Exchange(ref _versionsLoadStarted, 1) != 0)
            return Task.CompletedTask;
        return LoadVersionsAsync();
    }

    /// <summary>
    /// Rebuilds converter-driven collections so ComboBox items re-evaluate
    /// their display converters with the current language.
    /// Called by MainWindowViewModel.OnSelectedLanguageChanged.
    /// </summary>
    public void RefreshTranslations()
    {
        AvailableCategories = new ObservableCollection<string>(new[] { "", "adventure", "cursed", "magic", "technology", "exploration", "optimization" });
        AvailableSortOptions = new ObservableCollection<string>(new[] { "Relevance", "Downloads", "Newest", "Recently Updated" });

        BrowserSortFilter.SetOptions(AvailableSortOptions, SelectedSort);
        RefreshAvailableLoaders();
        OnPropertyChanged(nameof(SearchPlaceholder));
    }

    /// <summary>
    /// Builds the version list from real Modrinth modpacks: unions the "versions"
    /// arrays of the most-downloaded modpacks so the dropdown only contains
    /// stable releases that actually have at least one modpack (no snapshots,
    /// pre-releases or empty versions).
    /// </summary>
    private async Task LoadVersionsAsync()
    {
        try
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var offset in new[] { 0, 100, 200 })
            {
                var page = await ModrinthApiService.SearchAsync("", "", Array.Empty<string>(), "modpack", "downloads", offset, 100);
                if (page == null || page.Hits.Count == 0) break;
                foreach (var hit in page.Hits)
                    foreach (var v in hit.GameVersions)
                        if (IsStableRelease(v))
                            found.Add(v);
                if (page.Offset + page.Hits.Count >= page.TotalHits) break;
            }

            if (found.Count == 0) throw new Exception("empty");

            var sorted = found.OrderByDescending(ParseVersion).ToList();
            Dispatcher.UIThread.Post(() =>
            {
                AvailableVersions.Clear();
                AvailableVersions.Add("");
                foreach (var v in sorted)
                    AvailableVersions.Add(v);
                if (string.IsNullOrEmpty(SelectedVersion) && AvailableVersions.Count > 1)
                    SelectedVersion = "";
                BrowserVersionFilter.SetVersions(sorted);
            });
        }
        catch
        {
            try
            {
                var path = new MinecraftPath(ZenithPaths.AppDataDir);
                var launcher = new MinecraftLauncher(path);
                var versions = await LaunchService.WithManifestRetryAsync(() => launcher.GetAllVersionsAsync().AsTask());
                var releases = versions
                    .Where(v => v.Type == "release")
                    .Select(v => v.Name)
                    .Where(IsStableRelease)
                    .Distinct()
                    .OrderByDescending(ParseVersion)
                    .ToList();
                Dispatcher.UIThread.Post(() =>
                {
                    AvailableVersions.Clear();
                    AvailableVersions.Add("");
                    foreach (var v in releases) AvailableVersions.Add(v);
                    BrowserVersionFilter.SetVersions(releases);
                });
            }
            catch
            {
                AvailableVersions.Clear();
                AvailableVersions.Add("");
                AvailableVersions.Add("1.21.1");
                AvailableVersions.Add("1.20.1");
                AvailableVersions.Add("1.19.4");
                AvailableVersions.Add("1.18.2");
                AvailableVersions.Add("1.16.5");
                AvailableVersions.Add("1.12.2");
                AvailableVersions.Add("1.7.10");
            }
        }
    }

    private static bool IsStableRelease(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return false;
        return Regex.IsMatch(version, @"^\d+\.\d+(\.\d+)?$");
    }

    private static long ParseVersion(string version)
    {
        var parts = version.Split('.');
        long key = 0;
        for (int i = 0; i < 3; i++)
        {
            key *= 1000;
            if (i < parts.Length && long.TryParse(parts[i], out var n))
                key += Math.Min(n, 999);
        }
        return key;
    }

    partial void OnSelectedVersionChanged(string value)
    {
        if (_suppressFilterReload) return;
        RefreshAvailableLoaders();
        _ = ReloadAsync();
    }

    partial void OnSelectedCategoryChanged(string value)
    {
        if (!_suppressFilterReload) _ = ReloadAsync();
    }

    partial void OnSelectedLoaderChanged(string value)
    {
        if (!_suppressFilterReload) _ = ReloadAsync();
    }

    partial void OnSelectedSortChanged(string value)
    {
        BrowserSortFilter.SetSelected(value, notifyEvent: false);
        if (!_suppressFilterReload) _ = ReloadAsync();
    }

    /// <summary>
    /// Loader availability follows Minecraft history so ancient versions never
    /// offer loaders that did not exist yet (e.g. no Fabric for 1.5.2).
    /// Forge exists since 1.1, Fabric/Quilt since 1.14, NeoForge since 1.20.
    /// </summary>
    private void RefreshAvailableLoaders()
    {
        if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            RefreshAvailableLoadersSync();
        else
            Dispatcher.UIThread.Post(RefreshAvailableLoadersSync);
    }

    private void RefreshAvailableLoadersSync()
    {
        long key = string.IsNullOrWhiteSpace(SelectedVersion) ? long.MaxValue : ParseVersion(SelectedVersion);
        var defs = new List<(string Id, string DisplayName)>();
        if (key >= ParseVersion("1.14")) defs.Add(("fabric", "Fabric"));
        if (key >= ParseVersion("1.1")) defs.Add(("forge", "Forge"));
        if (key >= ParseVersion("1.20")) defs.Add(("neoforge", "NeoForge"));
        if (key >= ParseVersion("1.14")) defs.Add(("quilt", "Quilt"));

        var loaders = new List<string> { "" };
        foreach (var d in defs) loaders.Add(d.Id);

        AvailableLoaders.Clear();
        foreach (var l in loaders) AvailableLoaders.Add(l);
        if (!AvailableLoaders.Contains(SelectedLoader))
            SelectedLoader = "";
        OnPropertyChanged(nameof(SelectedLoader));

        BrowserLoaderFilter.SetAvailableLoaders(defs);
    }

    private string[] LoaderFacets =>
        BrowserLoaderFilter.SelectedLoaders.Count > 0
            ? BrowserLoaderFilter.SelectedLoaders.ToArray()
            : (string.IsNullOrWhiteSpace(SelectedLoader) ? Array.Empty<string>() : new[] { SelectedLoader.Trim().ToLowerInvariant() });

    internal string EffectiveVersion =>
        BrowserVersionFilter.SelectedVersions.Count > 0
            ? BrowserVersionFilter.SelectedVersions[0]
            : SelectedVersion;

    internal string[] EffectiveLoaderFacets =>
        SelectedProjectType is "mod" or "modpack"
            ? LoaderFacets
            : Array.Empty<string>();

    internal string EffectiveCurseForgeLoader =>
        SelectedProjectType is "mod" or "modpack"
            ? (LoaderFacets.FirstOrDefault() ?? SelectedLoader)
            : "";

    [RelayCommand]
    public void ClearSearch()
    {
        SearchQuery = "";
    }

    [RelayCommand]
    public void ResetFilters()
    {
        ResetFiltersCore(reload: true);
    }

    public void ResetFiltersCore(bool reload)
    {
        CatalogFirstPageCache.Clear();
        _searchCts?.Cancel();

        _suppressFilterReload = true;
        try
        {
            SearchQuery = "";
            SelectedCategory = "";
            SelectedSort = "Relevance";
            BrowserSortFilter.SetSelected("Relevance", notifyEvent: false);

            if (HasTargetInstance && TargetInstance != null)
            {
                ApplyTargetInstanceDefaultsToFilters();
            }
            else
            {
                SelectedVersion = "";
                SelectedLoader = "";
                BrowserVersionFilter.SelectVersions(Array.Empty<string>(), notifyEvent: false);
                RefreshAvailableLoadersSync();
                BrowserLoaderFilter.SelectLoaders(Array.Empty<string>(), notifyEvent: false);
            }
        }
        finally
        {
            _suppressFilterReload = false;
        }

        if (reload)
            _ = ReloadAsync(bypassCache: true);
    }

    [RelayCommand]
    public Task Search()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        return ReloadAsync(_searchCts.Token);
    }

    internal string BuildFirstPageCacheKey()
    {
        var vers = BrowserVersionFilter.SelectedVersions.Count > 0
            ? string.Join(",", BrowserVersionFilter.SelectedVersions)
            : SelectedVersion;
        var ldrs = string.Join(",", EffectiveLoaderFacets);
        return $"mp|{SelectedSource}|{SelectedProjectType}|{SelectedSort}|{SearchQuery.Trim()}|{vers}|{SelectedCategory}|{ldrs}";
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
        var cacheKey = BuildFirstPageCacheKey();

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
            var sort = CatalogMergeHelper.MapSortToModrinth(SelectedSort);
            var catSlug = SelectedCategory == "exploration" ? "adventure" : SelectedCategory;
            var categoryFilter = string.IsNullOrWhiteSpace(catSlug) ? Array.Empty<string>() : new[] { catSlug };
            if (SelectedSource == ContentSource.All)
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                var cfTask = CurseForgeApiService.SearchProjectsAsync(
                    SearchQuery,
                    SelectedProjectType,
                    EffectiveVersion,
                    EffectiveCurseForgeLoader,
                    0,
                    PageSize,
                    SelectedSort,
                    apiKey,
                    token);

                var mrTask = ModrinthApiService.SearchAsync(
                    SearchQuery,
                    EffectiveVersion,
                    EffectiveLoaderFacets,
                    SelectedProjectType,
                    sort,
                    categoryFilter,
                    0,
                    PageSize,
                    token,
                    BrowserVersionFilter.SelectedVersions);

                await Task.WhenAll(cfTask, mrTask);
                if (token.IsCancellationRequested || gen != _searchGeneration) return;

                var cfRes = cfTask.Result;
                var mrPage = mrTask.Result;

                var merged = CatalogMergeHelper.MergeProjectResults(mrPage?.Hits, cfRes?.Hits, SelectedSort);
                _totalHits = (mrPage?.TotalHits ?? 0) + (cfRes?.TotalHits ?? 0);
                _offset = merged.Count;

                foreach (var p in merged)
                {
                    Results.Add(p);
                    LoadIcon(p, gen);
                }
                UpdateInstalledFlags();
                StatusText = _totalHits == 0 ? L10n.T("mp_status_none") : "";
                CatalogFirstPageCache.Set(cacheKey, Results, _totalHits, StatusText);
                return;
            }

            if (SelectedSource == ContentSource.CurseForge || SelectedProjectType == "world")
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                var res = await CurseForgeApiService.SearchProjectsAsync(
                    SearchQuery,
                    SelectedProjectType,
                    EffectiveVersion,
                    EffectiveCurseForgeLoader,
                    0,
                    PageSize,
                    SelectedSort,
                    apiKey,
                    token);
                if (token.IsCancellationRequested || gen != _searchGeneration) return;
                if (res == null)
                {
                    StatusText = L10n.T("mp_status_unreachable");
                    return;
                }
                _totalHits = res.TotalHits;
                _offset = res.Limit;
                foreach (var p in res.Hits)
                {
                    Results.Add(p);
                    LoadIcon(p, gen);
                }
                UpdateInstalledFlags();
                StatusText = res.TotalHits == 0 ? L10n.T("mp_status_none") : "";
                CatalogFirstPageCache.Set(cacheKey, Results, _totalHits, StatusText);
                return;
            }

            var page = await ModrinthApiService.SearchAsync(SearchQuery, EffectiveVersion, EffectiveLoaderFacets, SelectedProjectType, sort, categoryFilter, 0, PageSize, token, BrowserVersionFilter.SelectedVersions);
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
            StatusText = page.TotalHits == 0 ? L10n.T("mp_status_none") : "";
            CatalogFirstPageCache.Set(cacheKey, Results, _totalHits, StatusText);
        }
        catch (OperationCanceledException)
        {
            // Cancelled cleanly
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && gen == _searchGeneration)
            {
                LauncherLog.Error("Modpack search failed", ex);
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

    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (IsBusy || IsLoadingMore || !HasMore) return;
        IsLoadingMore = true;
        var gen = _searchGeneration;
        try
        {
            var catSlug = SelectedCategory == "exploration" ? "adventure" : SelectedCategory;
            var categoryFilter = string.IsNullOrWhiteSpace(catSlug) ? Array.Empty<string>() : new[] { catSlug };
            var sort = CatalogMergeHelper.MapSortToModrinth(SelectedSort);
            if (SelectedSource == ContentSource.All)
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                var cfTask = CurseForgeApiService.SearchProjectsAsync(
                    SearchQuery,
                    SelectedProjectType,
                    EffectiveVersion,
                    EffectiveCurseForgeLoader,
                    _offset / 2,
                    PageSize,
                    SelectedSort,
                    apiKey);

                var mrTask = ModrinthApiService.SearchAsync(
                    SearchQuery,
                    EffectiveVersion,
                    EffectiveLoaderFacets,
                    SelectedProjectType,
                    sort,
                    categoryFilter,
                    _offset / 2,
                    PageSize,
                    default,
                    BrowserVersionFilter.SelectedVersions);

                await Task.WhenAll(cfTask, mrTask);
                if (gen != _searchGeneration) return;

                var cfRes = cfTask.Result;
                var mrPage = mrTask.Result;

                var merged = CatalogMergeHelper.MergeProjectResults(mrPage?.Hits, cfRes?.Hits, SelectedSort);
                if (merged.Count == 0)
                {
                    _offset = _totalHits;
                }
                else
                {
                    _offset += merged.Count;
                    _totalHits = (mrPage?.TotalHits ?? 0) + (cfRes?.TotalHits ?? 0);
                    CatalogMergeHelper.AppendDeduplicatedMergedResults(Results, merged, p => LoadIcon(p, gen));
                    UpdateInstalledFlags();
                }
                return;
            }

            if (SelectedSource == ContentSource.CurseForge || SelectedProjectType == "world")
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                var res = await CurseForgeApiService.SearchProjectsAsync(
                    SearchQuery,
                    SelectedProjectType,
                    EffectiveVersion,
                    EffectiveCurseForgeLoader,
                    _offset,
                    PageSize,
                    SelectedSort,
                    apiKey);
                if (res != null && gen == _searchGeneration)
                {
                    _totalHits = res.TotalHits;
                    if (res.Hits.Count == 0) _offset = _totalHits;
                    else
                    {
                        _offset += res.Limit;
                        CatalogMergeHelper.AppendDistinctById(Results, res.Hits, p => LoadIcon(p, gen));
                        UpdateInstalledFlags();
                    }
                }
                return;
            }

            var page = await ModrinthApiService.SearchAsync(SearchQuery, EffectiveVersion, EffectiveLoaderFacets, SelectedProjectType, sort, categoryFilter, _offset, PageSize, default, BrowserVersionFilter.SelectedVersions);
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
            LauncherLog.Error("Modpack load-more failed", ex);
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
        if (string.IsNullOrWhiteSpace(project.IconUrl) || project.HasIcon) return;
        _ = LoadIconAsync(project, generation);
    }

    private async Task LoadIconAsync(ModrinthProjectItemViewModel project, int generation)
    {
        try
        {
            var bytes = await ModrinthApiService.GetIconAsync(project.IconUrl);
            if (generation == _searchGeneration)
                project.SetIcon(bytes);
        }
        catch { }
    }
}
