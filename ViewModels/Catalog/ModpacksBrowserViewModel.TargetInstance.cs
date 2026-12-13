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

public partial class ModpacksBrowserViewModel
{
    [ObservableProperty] private InstanceModel? _targetInstance;
    [ObservableProperty] private string _selectedTargetWorld = "";

    public ObservableCollection<string> AvailableTargetWorlds { get; } = new();

    private Action? _onInstanceContentChanged;
    private bool _suppressFilterReload;
    private bool _isLoadingByProjectId;

    public bool HasTargetInstance => TargetInstance != null;
    public bool TargetHasModsSupport => TargetInstance == null || IsLoaderWithModsSupport(TargetInstance.LoaderType);
    public bool TargetHasShaderSupport => TargetInstance == null || IsLoaderWithShaderSupport(TargetInstance.LoaderType);
    public bool IsModpacksTabVisible => !HasTargetInstance;
    public bool IsModsTabVisible => !HasTargetInstance || TargetHasModsSupport;
    public bool IsShadersTabVisible => !HasTargetInstance || TargetHasShaderSupport;
    public bool IsTargetDataPackMode => HasTargetInstance && IsDataPacksTab;

    partial void OnTargetInstanceChanged(InstanceModel? value)
    {
        OnPropertyChanged(nameof(HasTargetInstance));
        OnPropertyChanged(nameof(TargetHasModsSupport));
        OnPropertyChanged(nameof(TargetHasShaderSupport));
        OnPropertyChanged(nameof(IsModpacksTabVisible));
        OnPropertyChanged(nameof(IsModsTabVisible));
        OnPropertyChanged(nameof(IsShadersTabVisible));
        OnPropertyChanged(nameof(IsTargetDataPackMode));
        OnPropertyChanged(nameof(ReinstallText));
    }

    partial void OnSelectedTargetWorldChanged(string value)
    {
        if (HasTargetInstance && IsDataPacksTab)
            UpdateInstalledFlags();
    }

    public static bool IsLoaderWithModsSupport(string? loader)
    {
        var normalized = loader?.Trim().ToLowerInvariant() ?? "";
        return normalized is "fabric" or "forge" or "neoforge" or "quilt";
    }

    public static bool IsLoaderWithShaderSupport(string? loader)
    {
        if (IsLoaderWithModsSupport(loader))
            return true;
        var normalized = loader?.Trim().ToLowerInvariant() ?? "";
        return normalized is "optifine" or "iris";
    }

    internal static string NormalizeLoaderFilterId(string? loaderType)
    {
        var normalized = loaderType?.Trim().ToLowerInvariant() ?? "";
        return normalized is "fabric" or "forge" or "neoforge" or "quilt" ? normalized : "";
    }

    internal static string NormalizeProjectTypeKey(string? contentType)
    {
        return (contentType ?? "").Trim().ToLowerInvariant() switch
        {
            "mod" or "mods" => "mod",
            "resourcepack" or "resource packs" or "resourcepacks" => "resourcepack",
            "shader" or "shaders" or "shader packs" or "shaderpacks" => "shader",
            "datapack" or "datapacks" or "data packs" => "datapack",
            "world" or "worlds" => "world",
            "modpack" or "modpacks" => "modpack",
            _ => "mod"
        };
    }

    internal static ContentType ResolveTargetContentType(string? projectType)
    {
        return NormalizeProjectTypeKey(projectType) switch
        {
            "resourcepack" => ContentType.ResourcePack,
            "shader" => ContentType.Shader,
            "datapack" => ContentType.DataPack,
            "world" => ContentType.World,
            _ => ContentType.Mod
        };
    }

    private string ResolveAllowedProjectTypeForTarget(string? requestedType)
    {
        var normalized = NormalizeProjectTypeKey(requestedType);
        if (normalized == "modpack")
            normalized = "mod";
        if (normalized == "mod" && !TargetHasModsSupport)
            normalized = "resourcepack";
        if (normalized == "shader" && !TargetHasShaderSupport)
            normalized = "resourcepack";
        return normalized;
    }

    public void EnterInstanceContext(
        InstanceModel instance,
        string contentType = "mod",
        string? selectedWorld = null,
        Action? onInstanceContentChanged = null,
        bool reload = true)
    {
        ArgumentNullException.ThrowIfNull(instance);

        InvalidatePages();
        _searchCts?.Cancel();
        CloseAuthorProfile();
        SelectedProject = null;
        PendingDelete = null;
        IsAddToInstanceOpen = false;

        _onInstanceContentChanged = onInstanceContentChanged;
        TargetInstance = instance;

        var resolvedType = ResolveAllowedProjectTypeForTarget(contentType);
        RefreshTargetInstanceWorlds(selectedWorld);

        _suppressFilterReload = true;
        try
        {
            SearchQuery = "";
            SelectedCategory = "";
            SelectedSort = "Relevance";
            BrowserSortFilter.SetSelected("Relevance", notifyEvent: false);

            SetProjectTypeWithoutReload(resolvedType);
            ApplyTargetInstanceDefaultsToFilters();
        }
        finally
        {
            _suppressFilterReload = false;
        }

        if (reload)
            _ = ReloadAsync();
    }

    public void ClearInstanceContext(bool reload = true)
    {
        InvalidatePages();
        _searchCts?.Cancel();
        CloseAuthorProfile();
        SelectedProject = null;
        PendingDelete = null;
        IsAddToInstanceOpen = false;
        TargetInstance = null;
        _onInstanceContentChanged = null;
        SelectedTargetWorld = "";
        AvailableTargetWorlds.Clear();

        _suppressFilterReload = true;
        try
        {
            SelectedVersion = "";
            BrowserVersionFilter.SelectVersions(Array.Empty<string>(), notifyEvent: false);
            SelectedLoader = "";
            RefreshAvailableLoadersSync();
            BrowserLoaderFilter.SelectLoaders(Array.Empty<string>(), notifyEvent: false);
        }
        finally
        {
            _suppressFilterReload = false;
        }

        if (reload)
            _ = ReloadAsync();
    }

    private void ApplyTargetInstanceDefaultsToFilters()
    {
        if (TargetInstance == null) return;

        var version = (TargetInstance.Version ?? "").Trim();
        SelectedVersion = version;
        BrowserVersionFilter.SelectVersions(
            string.IsNullOrWhiteSpace(version) ? Array.Empty<string>() : new[] { version },
            notifyEvent: false);

        RefreshAvailableLoadersSync();

        var loaderId = NormalizeLoaderFilterId(TargetInstance.LoaderType);
        SelectedLoader = loaderId;
        BrowserLoaderFilter.SelectLoaders(
            string.IsNullOrWhiteSpace(loaderId) ? Array.Empty<string>() : new[] { loaderId },
            notifyEvent: false);
    }

    private void SetProjectTypeWithoutReload(string type)
    {
        if (SelectedProjectType == type)
        {
            OnPropertyChanged(nameof(IsTargetDataPackMode));
            return;
        }

        SelectedProjectType = type;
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
    }

    public void RefreshTargetInstanceWorlds(string? preferredWorld = null)
    {
        AvailableTargetWorlds.Clear();
        if (TargetInstance == null || string.IsNullOrWhiteSpace(TargetInstance.Path))
        {
            SelectedTargetWorld = "";
            return;
        }

        var savesDir = Path.Combine(TargetInstance.Path, "saves");
        if (Directory.Exists(savesDir))
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(savesDir))
                {
                    var name = Path.GetFileName(dir);
                    if (File.Exists(Path.Combine(dir, "level.dat")))
                        AvailableTargetWorlds.Add(name);
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Failed to scan worlds in '{savesDir}': {ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(preferredWorld) &&
            AvailableTargetWorlds.Any(w => w.Equals(preferredWorld, StringComparison.OrdinalIgnoreCase)))
        {
            SelectedTargetWorld = AvailableTargetWorlds.First(w => w.Equals(preferredWorld, StringComparison.OrdinalIgnoreCase));
        }
        else if (AvailableTargetWorlds.Count > 0)
        {
            SelectedTargetWorld = AvailableTargetWorlds[0];
        }
        else
        {
            SelectedTargetWorld = "";
        }
    }

    [RelayCommand]
    private void SelectTargetWorld(string? world)
    {
        if (!string.IsNullOrWhiteSpace(world))
            SelectedTargetWorld = world;
    }

    /// <summary>Opens full project details by Modrinth project ID (used by installed-content double-click).</summary>
    public async Task OpenProjectByIdAsync(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return;
        try
        {
            FullProjectBusy = true;
            var full = await ModrinthApiService.GetFullProjectAsync(projectId);
            if (full == null) return;

            var contentType = ResolveTargetContentType(full.ProjectType);
            var isInstalled = TargetInstance != null &&
                ContentInstalledRegistry.IsMarkedInstalled(TargetInstance.Path, contentType, SelectedTargetWorld, full.Id);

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
                IsInstalled = isInstalled
            };
            if (!string.IsNullOrWhiteSpace(full.IconUrl))
                LoadIcon(project, _searchGeneration);

            _isLoadingByProjectId = true;
            try
            {
                SelectedProject = project;
            }
            finally
            {
                _isLoadingByProjectId = false;
            }

            ApplyLoadedProjectImmediate(full);
            _allVersions = await ModrinthApiService.GetProjectVersionsAsync(projectId);
            var memberMap = full.TeamMembers?
                .Where(m => !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.Username))
                .ToDictionary(m => m.Id, m => m.Username) ?? new Dictionary<string, string>();
            foreach (var v in _allVersions)
            {
                v.AuthorName = !string.IsNullOrWhiteSpace(v.AuthorId) && memberMap.TryGetValue(v.AuthorId, out var uname)
                    ? uname
                    : full.Author;
            }

            CatalogProjectDetailsHelper.PopulateVersionAndPlatformFilters(
                _allVersions,
                full,
                GameVersionFilter,
                PlatformFilterItems,
                autoSelectGameVersion: TargetInstance?.Version ?? EffectiveVersion,
                autoSelectLoaderType: TargetInstance?.LoaderType ?? EffectiveCurseForgeLoader,
                OnPlatformFilterSelectionChanged,
                out var filterGameVersions,
                out var filterPlatforms,
                out var selectedFilterPlatform);

            FilterGameVersions = filterGameVersions;
            FilterPlatforms = filterPlatforms;
            SelectedFilterPlatform = selectedFilterPlatform;
            OnPropertyChanged(nameof(PlatformFilterButtonText));
            OnPropertyChanged(nameof(IsAllPlatformsSelected));

            SelectedCompatibilityVersion = TargetInstance?.Version ?? "";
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
}
