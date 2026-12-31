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

    public string WeatherContextKey => IsDetailsOpen ? "Catalog:Details" : ResultsWeatherKey;

    internal string ResultsWeatherKey => SelectedProjectType switch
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
        ContentSource.Plugin => BrowserSourceFilter.ButtonText,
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

    partial void OnSelectedProjectTypeChanged(string value)
    {
        BrowserSourceFilter.SetProviders(value is "mod" or "modpack" ? Providers.Sources : []);
        if (value == "world" && SelectedSource != ContentSource.CurseForge)
            ChangeSource(ContentSource.CurseForge, reload: false);
        else if (SelectedSource == ContentSource.Plugin && BrowserSourceFilter.ProviderId == null)
            ChangeSource(ContentSource.Modrinth, reload: false);
    }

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
        if (BrowserSourceFilter.Providers.FirstOrDefault(p => p.Id.Equals(source, StringComparison.OrdinalIgnoreCase)) is { } custom)
        {
            custom.ChooseCommand.Execute(null);
            return;
        }
        var newSource = source?.ToLowerInvariant() switch
        {
            "all" or "both" => ContentSource.All,
            "curseforge" => ContentSource.CurseForge,
            _ => ContentSource.Modrinth
        };

        if (SelectedSource == newSource) return;
        ChangeSource(newSource);
    }

    private void ProvidersChanged()
    {
        var wasActive = _pages != null;
        BrowserSourceFilter.SetProviders(IsModsTab || IsModpacksTab ? Providers.Sources : []);
        if (SelectedProject?.Origin is { } origin && !Providers.Active(origin))
        {
            CancelReinstall();
            SelectedDetailVersion = null;
            CloseDetails();
        }
        if (ProjectForAddToInstance?.Origin is { } modal && !Providers.Active(modal)) CloseAddToInstance();
        if (PendingDelete?.Origin is { } delete && !Providers.Active(delete)) PendingDelete = null;
        if (!wasActive)
        {
            foreach (var item in Results.Where(p => p.Origin is { } source && !Providers.Active(source)).ToArray())
            {
                Results.Remove(item);
                item.Dispose();
            }
            OnPropertyChanged(nameof(IsEmpty));
        }
        if (SelectedSource is not (ContentSource.All or ContentSource.Plugin)) return;
        if (SelectedSource == ContentSource.Plugin && BrowserSourceFilter.ProviderId == null)
            ChangeSource(ContentSource.Modrinth, wasActive);
        else if (wasActive) _ = ReloadAsync();
    }

    private void ChangeSource(ContentSource newSource, bool reload = true)
    {
        if (SelectedProjectType == "world") newSource = ContentSource.CurseForge;
        SelectedSource = newSource;
        BrowserSourceFilter?.SetSource(newSource);
        OnPropertyChanged(nameof(IsAllSource));
        OnPropertyChanged(nameof(IsModrinthSource));
        OnPropertyChanged(nameof(IsCurseForgeSource));
        OnPropertyChanged(nameof(SourceButtonText));
        if (reload) _ = ReloadAsync();
    }

    partial void OnSearchQueryChanged(string value)
    {
        if (_suppressFilterReload) return;
        InvalidatePages();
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
            var (sorted, fromCatalog) = await CatalogVersionOptions.RunOnWorkerAsync(CatalogVersionOptions.LoadAsync).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                AvailableVersions.Clear();
                AvailableVersions.Add("");
                foreach (var v in sorted)
                    AvailableVersions.Add(v);
                if (fromCatalog && string.IsNullOrEmpty(SelectedVersion) && AvailableVersions.Count > 1)
                    SelectedVersion = "";
                BrowserVersionFilter.SetVersions(sorted);
            });
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to load catalog version list, using fallback versions: {ex.Message}");
            Dispatcher.UIThread.Post(() =>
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
            });
        }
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
        var defs = CatalogVersionOptions.Loaders(SelectedVersion);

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
        InvalidatePages();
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

    [ObservableProperty, NotifyPropertyChangedFor(nameof(SearchError))]
    private string? _searchFailure;

    public string SearchError => SearchFailure switch
    {
        null => "",
        "" => L10n.T("mp_status_unreachable"),
        var detail => string.Format(L10n.T("mp_status_failed"), detail)
    };

    [RelayCommand]
    public Task Search()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        return ReloadAsync(_searchCts.Token, bypassCache: SearchFailure != null);
    }

    private CatalogQuery CurrentQuery() => new(SelectedSource, SelectedProjectType, SelectedSort, SearchQuery,
        EffectiveVersion, BrowserVersionFilter.SelectedVersions, SelectedCategory, EffectiveLoaderFacets, EffectiveCurseForgeLoader,
        BrowserSourceFilter.ProviderId);

    internal string BuildFirstPageCacheKey() => CurrentQuery().CacheKey;
    internal string CurrentPresentationKey => CatalogSearchSession.BuildPresentationKey(CurrentQuery());
    internal string? LoadedPresentationKey => _pages?.PresentationKey;
    private int _firstPageRowCount;
    // A fresh category starts at page one. Deeply browsed rows can still travel
    // on screen, but cannot match that first page and must not be parked.
    internal string? ParkablePresentationKey =>
        _firstPageRowCount > 0 && Results.Count == _firstPageRowCount ? LoadedPresentationKey : null;

    private void ReplaceResults(IEnumerable<ModrinthProjectItemViewModel> items)
    {
        foreach (var r in Results) { try { r.Dispose(); } catch { } }
        Results.Clear();
        foreach (var item in items)
        {
            ApplyPackTransfer(item);
            Results.Add(item);
        }
        OnPropertyChanged(nameof(IsInitialLoading));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void InvalidatePages()
    {
        Interlocked.Increment(ref _searchGeneration);
        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = null;
        _pages = null;
        _firstPageRowCount = 0;
        IsLoadingMore = false;
        IsBusy = false;
        OnPropertyChanged(nameof(HasMore));
    }

    public async Task ReloadAsync(CancellationToken token = default, bool bypassCache = false)
    {
        if (Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(() => ReloadAsync(token, bypassCache));
            return;
        }
        InvalidatePages();
        var gen = _searchGeneration;
        if (token.IsCancellationRequested) return;
        CancellationTokenSource pageCts;
        try
        {
            pageCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        _pageCts = pageCts;
        var pageToken = pageCts.Token;
        IsBusy = true;
        try
        {
            var pages = new CatalogSearchSession(CurrentQuery(), GetCurseForgeApiKey, PageReader, Providers, SearchService);
            SearchFailure = null;
            StatusText = "";
            ReplaceResults(Array.Empty<ModrinthProjectItemViewModel>());
            _pages = pages;
            if (!bypassCache && pages.RestoreFirstPage() is { } cached)
            {
                AppendPage(cached, gen);
                return;
            }
            await FetchPageAsync(pages, gen, true, pageToken);
        }
        finally
        {
            if (gen == _searchGeneration)
            {
                _firstPageRowCount = SearchFailure == null ? Results.Count : 0;
                IsBusy = false;
                OnPropertyChanged(nameof(IsInitialLoading));
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(HasMore));
            }
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task LoadMoreAsync()
    {
        if (Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(LoadMoreAsync);
            return;
        }
        if (IsBusy || IsLoadingMore || _pages is not { HasMore: true } pages || _pageCts is not { IsCancellationRequested: false } pageCts) return;
        var gen = _searchGeneration;
        var pageToken = pageCts.Token;
        IsLoadingMore = true;
        try { await FetchPageAsync(pages, gen, false, pageToken); }
        finally
        {
            if (gen == _searchGeneration)
            {
                IsLoadingMore = false;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(HasMore));
            }
        }
    }

    internal Func<ContentSource, int, CancellationToken, Task<CatalogPage?>>? PageReader { get; init; }

    private async Task FetchPageAsync(CatalogSearchSession pages, int gen, bool firstPage, CancellationToken token)
    {
        try
        {
            var (hits, failed) = await pages.NextAsync(Results.Select(Snapshot), firstPage, token, partial =>
            {
                if (gen != _searchGeneration || token.IsCancellationRequested || partial.Count == 0) return;
                AppendPage(partial, gen);
                if (firstPage)
                {
                    OnPropertyChanged(nameof(IsInitialLoading));
                    OnPropertyChanged(nameof(IsEmpty));
                }
            });
            if (gen != _searchGeneration || token.IsCancellationRequested) return;
            if (hits.Count > 0)
                AppendPage(hits, gen);
            SearchFailure = failed ? (pages.FailureDetail ?? "") : null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (gen != _searchGeneration || token.IsCancellationRequested) return;
            LauncherLog.Error("Catalog search failed", ex);
            SearchFailure = ex.Message;
        }
    }

    private void AppendPage(IReadOnlyList<CatalogHit> hits, int gen)
    {
        foreach (var hit in hits)
        {
            if (hit.Origin != null && !Providers.Active(hit.Origin)) continue;
            var item = CatalogCardMapper.Materialize(hit);
            ApplyPackTransfer(item);
            // Merge later provider completions and pages into the same visible ordering.
            var index = Results.Count;
            if (SelectedSort == "Downloads")
                while (index > 0 && Results[index - 1].Downloads < item.Downloads) index--;
            else if (SelectedSort == "Newest")
                while (index > 0 && Results[index - 1].Created < item.Created) index--;
            else if (SelectedSort == "Recently Updated")
                while (index > 0 && Results[index - 1].Updated < item.Updated) index--;
            Results.Insert(index, item);
            LoadIcon(item, gen);
        }
        UpdateInstalledFlags();
    }

    private void LoadIcon(ModrinthProjectItemViewModel project, int generation)
    {
        if (string.IsNullOrWhiteSpace(project.IconUrl) || project.HasIcon) return;
        var request = project.BeginIconLoad();
        _ = CatalogProjectLookup.LoadIconAsync(project.IconUrl, bytes =>
            project.CompleteIconLoad(request, generation == _searchGeneration ? bytes : null));
    }
}
