using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ModpacksBrowserViewModel : ObservableObject, IDisposable
{
    private readonly CatalogProfileSession _profiles;
    internal ContentProviders Providers { get; } = new();
    internal ICatalogSearchService? SearchService { get; set; }
    internal ICatalogDownloadService DownloadService { get; set; } = new CatalogDownloadService();
    private CatalogSearchSession? _pages;
    private readonly IInstanceService _instanceService;
    private readonly ModLoaderService _modLoaderService;
    private readonly Action? _onInstalled;
    private CancellationTokenSource? _pageCts;
    private bool _showInstallFeedback;

    public ObservableCollection<ModrinthProjectItemViewModel> Results { get; private set; } = new();

    // The view owns the previous collection until the outgoing list is offscreen.
    internal ObservableCollection<ModrinthProjectItemViewModel> TakeOutgoingResults()
    {
        var outgoing = Results;
        Results = new();
        OnPropertyChanged(nameof(Results));
        return outgoing;
    }

    // A parked visual page can become the actual live collection without
    // recreating its templates only after the fresh query has proven equivalence.
    internal bool TryAdoptIdenticalPresentation(ObservableCollection<ModrinthProjectItemViewModel> parked, string? queryKey)
    {
        if (queryKey == null || queryKey != LoadedPresentationKey || queryKey != CurrentPresentationKey ||
            IsBusy || IsLoadingMore || SearchError.Length != 0 || parked.Count == 0 ||
            Results.Count != parked.Count || ReferenceEquals(Results, parked))
            return false;
        for (int i = 0; i < parked.Count; i++)
        {
            var a = parked[i];
            var b = Results[i];
            if (a.Source != b.Source || !Equals(a.Origin, b.Origin) || a.ProjectId != b.ProjectId ||
                a.Slug != b.Slug || a.Title != b.Title || a.Author != b.Author || a.Description != b.Description ||
                a.Downloads != b.Downloads || a.Follows != b.Follows || a.IconUrl != b.IconUrl ||
                a.Created != b.Created || a.Updated != b.Updated || a.ProjectType != b.ProjectType ||
                !a.GameVersions.SequenceEqual(b.GameVersions) || !a.Categories.SequenceEqual(b.Categories) ||
                !a.Loaders.SequenceEqual(b.Loaders) || a.IsInstalling || b.IsInstalling ||
                a.InterruptedPack != null || b.InterruptedPack != null || a.IsInstalled != b.IsInstalled ||
                a.InstalledVersion != b.InstalledVersion || a.InstalledGameVersion != b.InstalledGameVersion ||
                (!string.IsNullOrWhiteSpace(a.IconUrl) && !a.HasIcon))
                return false;
        }

        var fresh = Results;
        Results = parked;
        OnPropertyChanged(nameof(Results));
        // Fresh icon callbacks may still finish; disposed rows ignore them.
        foreach (var row in fresh) row.Dispose();
        return true;
    }

    [ObservableProperty]
    private AuthorProfileViewModel? _currentAuthorProfileVm;

    partial void OnCurrentAuthorProfileVmChanging(AuthorProfileViewModel? value)
    {
        var oldAuthor = _currentAuthorProfileVm;
        if (oldAuthor != null && !ReferenceEquals(oldAuthor, value))
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { oldAuthor.Dispose(); } catch { }
            }, DispatcherPriority.Background);
        }
    }

    public bool IsAuthorProfileOpen => CurrentAuthorProfileVm != null;

    public Action<bool>? OnAuthorProfileChanged { get; set; }
    public Func<string>? GetCurseForgeApiKey { get; set; }
    public Action<ModrinthProjectItemViewModel?>? OnProjectSelectedChanged { get; set; }

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isLoadingMore;

    public bool IsInitialLoading => IsBusy && Results.Count == 0;
    public bool IsEmpty => Results.Count == 0 && !IsBusy && !IsLoadingMore;
    public bool HasMore => _pages?.HasMore == true;

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsInitialLoading));
        OnPropertyChanged(nameof(IsEmpty));
    }

    public ModpacksBrowserViewModel(IInstanceService instanceService, ModLoaderService modLoaderService, Action? onInstalled = null)
    {
        _instanceService = instanceService;
        _profiles = new(instanceService);
        _modLoaderService = modLoaderService;
        _onInstalled = onInstalled;
        BrowserSourceFilter = new SourceFilterViewModel(SelectedSource, s =>
        {
            ChangeSource(s);
        });
        Providers.Changed += ProvidersChanged;
        AvailableCategories = new ObservableCollection<string>(new[] { "", "adventure", "cursed", "magic", "technology", "exploration", "optimization" });
        RefreshAvailableLoaders();
        GameVersionFilter.FilterChanged += () =>
        {
            CurrentVersionPage = 1;
            RefreshPagination();
            OnPropertyChanged(nameof(VersionList));
        };
        BrowserVersionFilter.FilterChanged += () =>
        {
            if (!_suppressFilterReload)
                _ = ReloadAsync();
        };
        BrowserLoaderFilter.FilterChanged += () =>
        {
            if (!_suppressFilterReload)
                _ = ReloadAsync();
        };
        BrowserSortFilter.SortChanged += (newSort) =>
        {
            SelectedSort = newSort;
        };
        L10n.LanguageChanged += RefreshLanguage;
        // Defer version & catalog requests until Modpacks view is opened (fast cold start)
    }

    [RelayCommand]
    public void OpenAuthorProfile(string? author)
    {
        if (string.IsNullOrWhiteSpace(author) || SelectedProject?.IsCustomSource == true) return;
        var vm = new AuthorProfileViewModel();
        vm.OnCloseRequested = () =>
        {
            CurrentAuthorProfileVm = null;
            OnPropertyChanged(nameof(IsAuthorProfileOpen));
            OnAuthorProfileChanged?.Invoke(false);
        };
        vm.OnOpenProjectRequested = project =>
        {
            CurrentAuthorProfileVm = null;
            OnPropertyChanged(nameof(IsAuthorProfileOpen));
            OnAuthorProfileChanged?.Invoke(false);
            OpenProjectPage(project);
        };
        CurrentAuthorProfileVm = vm;
        OnPropertyChanged(nameof(IsAuthorProfileOpen));
        OnAuthorProfileChanged?.Invoke(true);
        _ = vm.LoadAuthorAsync(author);
    }

    [RelayCommand]
    public void CloseAuthorProfile()
    {
        CurrentAuthorProfileVm = null;
        OnPropertyChanged(nameof(IsAuthorProfileOpen));
        OnAuthorProfileChanged?.Invoke(false);
    }

    private void RefreshLanguage()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshLanguage);
            return;
        }
        OnPropertyChanged(nameof(SearchPlaceholder));
        OnPropertyChanged(nameof(SearchError));
        foreach (var item in Results) item.RefreshLanguage();
    }

    public void Dispose()
    {
        Providers.Changed -= ProvidersChanged;
        L10n.LanguageChanged -= RefreshLanguage;
        GameVersionFilter.Dispose();
        BrowserVersionFilter.Dispose();
        BrowserLoaderFilter.Dispose();
        BrowserSortFilter.Dispose();
        ReleasePage();
    }

    // The shell reuses the browser and its localized filters across visits.
    internal void ReleasePage()
    {
        InvalidatePages();
        try { _searchCts?.Cancel(); _searchCts?.Dispose(); _searchCts = null; } catch { }
        try { _reinstallCts?.Cancel(); _reinstallCts?.Dispose(); _reinstallCts = null; } catch { }
        try { _fullProjectCts?.Cancel(); _fullProjectCts?.Dispose(); _fullProjectCts = null; } catch { }
        try { if (_prevSelectedProject != null && _selectedProjectPropChanged != null) _prevSelectedProject.PropertyChanged -= _selectedProjectPropChanged; } catch { }
        _prevSelectedProject = null;
        _selectedProjectPropChanged = null;
        try { CurrentAuthorProfileVm?.Dispose(); CurrentAuthorProfileVm = null; } catch { }
        try { FullProject?.Dispose(); FullProject = null; } catch { }
        try { HeaderImage?.Dispose(); HeaderImage = null; } catch { }
        SelectedProject = null;
        CloseAddToInstance();
        SelectedDetailVersion = null;
        SelectedVersionForDetails = null;

        ActiveGalleryModalItem = null;
        PendingDelete = null;
        _allVersions.Clear();
        PlatformFilterItems.Clear();
        foreach (var r in Results)
        {
            try { r.Dispose(); } catch { }
        }
        Results.Clear();
        ModrinthApiService.ClearMemoryCache();
    }
}
