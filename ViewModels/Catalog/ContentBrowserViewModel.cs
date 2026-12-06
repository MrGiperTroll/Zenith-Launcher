using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ContentBrowserViewModel : ObservableObject, IDisposable
{
    private const int PageSize = 20;

    private readonly string _gameVersion;
    private readonly string _loaderType;
    private readonly string _instancePath;
    private readonly Action<string> _reportStatus;
    private readonly Action _refreshAll;
    private readonly Func<bool> _hasModsSupport;
    private int _offset;
    private int _totalHits;
    private bool _showInstallFeedback;
    private bool _disposed;

    public ObservableCollection<ModrinthProjectItemViewModel> Results { get; } = new();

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
    public Action<ModrinthProjectItemViewModel?>? OnProjectSelectedChanged { get; set; }
    public Func<string>? GetCurseForgeApiKey { get; set; }

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isLoadingMore;

    public bool HasModsSupport => _hasModsSupport();
    public bool HasShaderSupport => HasModsSupport || _loaderType.Trim().Equals("OptiFine", StringComparison.OrdinalIgnoreCase) || _loaderType.Trim().Equals("Iris", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ContentType> AvailableContentTypes
    {
        get
        {
            var list = new List<ContentType> { ContentType.Mod, ContentType.ResourcePack, ContentType.Shader, ContentType.DataPack, ContentType.World };
            if (!HasModsSupport) list.Remove(ContentType.Mod);
            if (!HasShaderSupport) list.Remove(ContentType.Shader);
            return list;
        }
    }

    public string FilterLabel
    {
        get
        {
            var loaders = CatalogMergeHelper.MapLoaders(_loaderType);
            var loaderStr = loaders.Length == 0 ? "any loader" : string.Join(" / ", loaders);
            return $"Minecraft {_gameVersion} • {loaderStr}";
        }
    }

    public string InstanceInfoText => $"{Path.GetFileName(_instancePath)} • Minecraft {_gameVersion} • {_loaderType}";
    public string InstanceName => Path.GetFileName(_instancePath);
    public string InstanceVersion => _gameVersion;
    public string InstanceLoader => _loaderType;
    public string InstancePath => _instancePath;

    public bool IsInitialLoading => IsBusy && Results.Count == 0;
    public bool IsEmpty => Results.Count == 0 && !IsBusy && !IsLoadingMore;
    public bool HasMore => _offset < _totalHits;

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsInitialLoading));
        OnPropertyChanged(nameof(IsEmpty));
    }

    public ContentBrowserViewModel(
        string gameVersion,
        string loaderType,
        string instancePath,
        Action<string> reportStatus,
        Action refreshAll,
        Func<bool> hasModsSupport,
        ContentType initialType = ContentType.Mod)
    {
        _gameVersion = gameVersion;
        _loaderType = loaderType;
        _instancePath = instancePath;
        _reportStatus = reportStatus;
        _refreshAll = refreshAll;
        _hasModsSupport = hasModsSupport;

        if (initialType == ContentType.Mod && !HasModsSupport)
            initialType = ContentType.ResourcePack;
        if (initialType == ContentType.Shader && !HasShaderSupport)
            initialType = ContentType.ResourcePack;
        _initialType = initialType;
        SelectedContentType = initialType;

        CategoryFilter.PopulateItems(initialType, HasModsSupport, HasShaderSupport);

        BrowserSourceFilter = new SourceFilterViewModel(SelectedSource, s =>
        {
            SelectSource(s switch { ContentSource.All => "all", ContentSource.CurseForge => "curseforge", _ => "modrinth" });
        });

        RefreshWorlds();
        UpdateAvailableTags();
        UpdateAvailableTagFilter();
        BrowserTagFilter.TagChanged += selectedTag => { _ = ReloadAsync(); };
        CategoryFilter.FilterChanged += () =>
        {
            if (CategoryFilter.SelectedTypes.Count == 1)
            {
                var single = CategoryFilter.SelectedTypes[0];
                if (_selectedContentType != single)
                {
                    _selectedContentType = single;
                    UpdateAvailableTags();
                    UpdateAvailableTagFilter();
                    OnPropertyChanged(nameof(SelectedContentType));
                    OnPropertyChanged(nameof(IsDataPackSelected));
                }
            }
            _ = ReloadAsync();
        };
        BrowserSortFilter.SortChanged += (newSort) =>
        {
            SelectedSort = newSort switch
            {
                "Downloads" => ContentSortOption.Downloads,
                "Newest" => ContentSortOption.Newest,
                "Recently Updated" => ContentSortOption.RecentlyUpdated,
                _ => ContentSortOption.Relevance
            };
        };
        GameVersionFilter.FilterChanged += () =>
        {
            CurrentVersionPage = 1;
            RefreshPagination();
            OnPropertyChanged(nameof(VersionList));
        };
        _ = ReloadAsync();
    }

    [RelayCommand]
    public void OpenAuthorProfile(string? author)
    {
        if (string.IsNullOrWhiteSpace(author)) return;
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _searchGeneration);
        try { _searchCts?.Cancel(); } catch { }
        try { _searchCts?.Dispose(); _searchCts = null; } catch { }
        try { _fullProjectCts?.Cancel(); } catch { }
        try { _fullProjectCts?.Dispose(); _fullProjectCts = null; } catch { }
        try { _prevSelectedProject!.PropertyChanged -= _selectedProjectPropChanged; } catch { }
        _prevSelectedProject = null;
        _selectedProjectPropChanged = null;
        try { CurrentAuthorProfileVm?.Dispose(); CurrentAuthorProfileVm = null; } catch { }
        try { FullProject?.Dispose(); FullProject = null; } catch { }
        try { HeaderImage?.Dispose(); HeaderImage = null; } catch { }
        SelectedProject = null;
        SelectedDetailVersion = null;
        SelectedVersionForDetails = null;
        SelectedVersionToInstall = null;
        ActiveGalleryModalItem = null;
        PendingDelete = null;
        _allVersions.Clear();
        PlatformFilterItems.Clear();
        AvailableTags.Clear();
        AvailableWorlds.Clear();
        foreach (var r in Results) { try { r.Dispose(); } catch { } }
        Results.Clear();
        try { CategoryFilter.Dispose(); } catch { }
        try { BrowserSortFilter.Dispose(); } catch { }
        try { BrowserTagFilter.Dispose(); } catch { }
        try { GameVersionFilter.Dispose(); } catch { }
        OnProjectSelectedChanged = null;
        OnAuthorProfileChanged = null;
        GetCurseForgeApiKey = null;
        GC.SuppressFinalize(this);
    }
}
