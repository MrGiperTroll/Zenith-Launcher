using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels.Common;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class AuthorProfileViewModel : ViewModelBase, IDisposable
{
    [ObservableProperty]
    private ModrinthUserProfile? _profile;

    public string Username => Profile?.Username ?? "";

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _selectedCategory = "all";

    public bool IsCategoryAll => SelectedCategory == "all";
    public bool IsCategoryMods => SelectedCategory == "mod";
    public bool IsCategoryPlugins => SelectedCategory == "plugin";

    public ObservableCollection<ModrinthProjectItemViewModel> AllProjects { get; } = new();
    public ObservableCollection<ModrinthProjectItemViewModel> FilteredProjects { get; } = new();

    public int ProjectsCount => AllProjects.Count;

    public string ProjectsCountDisplay => string.Format(L10n.T("author_projects_count"), ProjectsCount);

    public string TotalDownloadsDisplay
    {
        get
        {
            long total = AllProjects.Sum(p => p.Downloads);
            string num = total >= 1_000_000_000
                ? $"{total / 1e9:0.#}B"
                : total >= 1_000_000
                    ? $"{total / 1e6:0.#}M"
                    : total >= 1_000
                        ? $"{total / 1e3:0.#}K"
                        : total.ToString();
            return string.Format(L10n.T("author_downloads_count"), num);
        }
    }

    public Action<ModrinthProjectItemViewModel>? OnOpenProjectRequested { get; set; }
    public Action? OnCloseRequested { get; set; }
    private System.Threading.CancellationTokenSource? _loadCts;
    private volatile bool _disposed;
    private readonly Func<string, System.Threading.CancellationToken, Task<ModrinthAuthorData?>> _getProfile;
    private readonly Func<string, System.Threading.CancellationToken, Task<List<CatalogHit>>> _getProjects;
    private readonly Func<string, Task<byte[]?>> _getImage;

    public AuthorProfileViewModel() : this(ModrinthApiService.GetUserProfileAsync,
        ModrinthApiService.GetUserProjectsAsync, ModrinthApiService.GetIconAsync) { }

    internal AuthorProfileViewModel(
        Func<string, System.Threading.CancellationToken, Task<ModrinthAuthorData?>> getProfile,
        Func<string, System.Threading.CancellationToken, Task<List<CatalogHit>>> getProjects,
        Func<string, Task<byte[]?>> getImage)
    {
        _getProfile = getProfile;
        _getProjects = getProjects;
        _getImage = getImage;
    }

    public async Task LoadAuthorAsync(string usernameOrId)
    {
        if (_disposed) return;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new System.Threading.CancellationTokenSource();
        var token = _loadCts.Token;

        IsLoading = true;
        foreach (var old in AllProjects) old.Dispose();
        AllProjects.Clear();
        FilteredProjects.Clear();

        try
        {
            var user = await _getProfile(usernameOrId, token);
            if (_disposed || token.IsCancellationRequested)
            {

                return;
            }
            Profile?.Dispose();
            var author = user ?? new ModrinthAuthorData { Username = usernameOrId };
            var profile = new ModrinthUserProfile
            {
                Id = author.Id, Username = author.Username, Name = author.Name, Bio = author.Bio,
                AvatarUrl = author.AvatarUrl, Created = author.Created, Role = author.Role
            };

            Profile = profile;
            var projects = await _getProjects(usernameOrId, token);
            if (_disposed || token.IsCancellationRequested)
            {

                return;
            }
            foreach (var p in projects.OrderByDescending(x => x.Downloads))
            {
                AllProjects.Add(CatalogCardMapper.Materialize(p));
            }
            ApplyFilter();
            OnPropertyChanged(nameof(ProjectsCount));
            OnPropertyChanged(nameof(ProjectsCountDisplay));
            OnPropertyChanged(nameof(TotalDownloadsDisplay));
            _ = LoadImagesAsync(profile, AllProjects.ToArray(), token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LauncherLog.Error("Failed to load catalog author", ex); }
        finally
        {
            if (!_disposed && !token.IsCancellationRequested)
                IsLoading = false;
        }
    }

    private async Task LoadImagesAsync(ModrinthUserProfile profile, ModrinthProjectItemViewModel[] cards,
        System.Threading.CancellationToken token)
    {
        try
        {
            var targets = new List<(string Url, Action<byte[]?> Publish)> { (profile.AvatarUrl, profile.SetAvatar) };
            targets.AddRange(cards.Select(card => (card.IconUrl, (Action<byte[]?>)card.SetIcon)));
            await Parallel.ForEachAsync(targets.Where(x => !string.IsNullOrWhiteSpace(x.Url)),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token },
                async (target, cancellation) =>
                {
                    try
                    {
                        var bytes = await _getImage(target.Url).WaitAsync(cancellation).ConfigureAwait(false);
                        if (!cancellation.IsCancellationRequested) target.Publish(bytes);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                    catch (Exception ex) { LauncherLog.Error("Author image load failed", ex); }
                });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    [RelayCommand]
    private void SelectCategory(string category)
    {
        SelectedCategory = category;
        OnPropertyChanged(nameof(IsCategoryAll));
        OnPropertyChanged(nameof(IsCategoryMods));
        OnPropertyChanged(nameof(IsCategoryPlugins));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        FilteredProjects.Clear();
        var cat = (SelectedCategory ?? "all").ToLowerInvariant();
        foreach (var p in AllProjects)
        {
            if (cat == "all")
            {
                FilteredProjects.Add(p);
            }
            else if (cat == "mod" && (p.ProjectType.Equals("mod", StringComparison.OrdinalIgnoreCase) || p.ProjectType.Equals("modpack", StringComparison.OrdinalIgnoreCase)))
            {
                FilteredProjects.Add(p);
            }
            else if (cat == "plugin" && (p.ProjectType.Equals("plugin", StringComparison.OrdinalIgnoreCase) || p.ProjectType.Equals("datapack", StringComparison.OrdinalIgnoreCase)))
            {
                FilteredProjects.Add(p);
            }
        }
    }

    [RelayCommand]
    private void OpenProject(ModrinthProjectItemViewModel? project)
    {
        if (project != null)
        {
            OnOpenProjectRequested?.Invoke(project);
        }
    }

    [RelayCommand]
    private void CloseProfile()
    {
        OnCloseRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenWebsite()
    {
        if (Profile != null && !string.IsNullOrWhiteSpace(Profile.WebsiteUrl))
        {
            ZenithLauncher.Services.Catalog.CatalogDownloadHelper.OpenUrlExternal(
                Profile.WebsiteUrl, "Failed to open author website");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _loadCts?.Cancel(); _loadCts?.Dispose(); } catch { }
        _loadCts = null;
        Profile?.Dispose();
        Profile = null;
        foreach (var p in AllProjects)
        {
            p.Dispose();
        }
        AllProjects.Clear();
        FilteredProjects.Clear();
        OnOpenProjectRequested = null;
        OnCloseRequested = null;
    }
}
