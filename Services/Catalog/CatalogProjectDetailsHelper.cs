using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Services.Catalog;

/// <summary>
/// Shared helper for loading and hydrating full-project details metadata,
/// gallery preloading, team-member author names, and version/platform filter options.
/// </summary>
public static class CatalogProjectDetailsHelper
{
    public sealed record LoadedFilterMetadata(
        IReadOnlyList<string> FilterGameVersions,
        IReadOnlyList<string> FilterPlatforms,
        string SelectedFilterPlatform);

    public static async Task<(ModrinthFullProject? Project, List<ModrinthProjectVersion> Versions, LoadedFilterMetadata? Filters)>
        LoadCurseForgeDetailsAsync(
            string projectId,
            string apiKey,
            GameVersionFilterViewModel gameVersionFilter,
            ObservableCollection<FilterCheckItem> platformFilterItems,
            Action<ModrinthFullProject?> applyProjectImmediate,
            Action onPlatformSelectionChanged,
            Func<bool> shouldAbort,
            CancellationToken token = default,
            IReadOnlyCollection<string>? autoSelectGameVersions = null)
    {
        var cf = await CurseForgeApiService.GetFullProjectAsync(projectId, apiKey, token);
        if (shouldAbort() || token.IsCancellationRequested)
        {
            cf?.Dispose();
            return (null, new List<ModrinthProjectVersion>(), null);
        }

        applyProjectImmediate(cf);

        var versions = await CurseForgeApiService.GetProjectVersionsAsync(projectId, apiKey, token);
        if (shouldAbort())
            return (cf, versions, null);

        if (cf == null)
            return (null, versions, null);

        cf.Versions = versions;
        PopulateVersionAndPlatformFilters(
            versions,
            cf,
            gameVersionFilter,
            platformFilterItems,
            autoSelectGameVersion: null,
            autoSelectLoaderType: null,
            onPlatformSelectionChanged,
            out var filterGameVersions,
            out var filterPlatforms,
            out var selectedFilterPlatform);
        SelectMatchingGameVersions(gameVersionFilter, autoSelectGameVersions);

        return (cf, versions, new LoadedFilterMetadata(filterGameVersions, filterPlatforms, selectedFilterPlatform));
    }

    public static async Task<(ModrinthFullProject? Project, List<ModrinthProjectVersion> Versions, LoadedFilterMetadata? Filters)>
        LoadModrinthDetailsAsync(
            ModrinthProjectItemViewModel project,
            GameVersionFilterViewModel gameVersionFilter,
            ObservableCollection<FilterCheckItem> platformFilterItems,
            bool isGalleryTabActive,
            string? autoSelectGameVersion,
            string? autoSelectLoaderType,
            Action<ModrinthFullProject?> applyProjectImmediate,
            Action onBeforePopulateFilters,
            Action onPlatformSelectionChanged,
            Func<Bitmap?> getHeaderImage,
            Action<Bitmap?> setHeaderImage,
            Func<ModrinthFullProject?> getCurrentFullProject,
            Func<bool> shouldAbort,
            CancellationToken token,
            IReadOnlyCollection<string>? autoSelectGameVersions = null)
    {
        var full = await ModrinthApiService.GetFullProjectAsync(project.ProjectId, token);
        if (shouldAbort())
        {
            full?.Dispose();
            return (null, new List<ModrinthProjectVersion>(), null);
        }

        applyProjectImmediate(full);

        var versions = await ModrinthApiService.GetProjectVersionsAsync(project.ProjectId, cancellationToken: token);
        if (shouldAbort())
            return (full, versions, null);

        if (full == null)
            return (null, versions, null);

        ApplyModrinthMetadata(full, versions, project.Author, isGalleryTabActive);
        onBeforePopulateFilters();

        PopulateVersionAndPlatformFilters(
            versions,
            full,
            gameVersionFilter,
            platformFilterItems,
            autoSelectGameVersion,
            autoSelectLoaderType,
            onPlatformSelectionChanged,
            out var filterGameVersions,
            out var filterPlatforms,
            out var selectedFilterPlatform);
        if (string.IsNullOrWhiteSpace(autoSelectGameVersion))
            SelectMatchingGameVersions(gameVersionFilter, autoSelectGameVersions);

        CatalogDownloadHelper.LoadHeaderBannerInBackground(
            full.HeaderImageUrl,
            shouldAbort,
            () => ReferenceEquals(getCurrentFullProject(), full),
            getHeaderImage,
            setHeaderImage,
            token);

        return (full, versions, new LoadedFilterMetadata(filterGameVersions, filterPlatforms, selectedFilterPlatform));
    }

    public static void ApplyModrinthMetadata(
        ModrinthFullProject full,
        List<ModrinthProjectVersion> allVersions,
        string? fallbackAuthor,
        bool isGalleryTabActive)
    {
        full.Versions = allVersions;
        if (isGalleryTabActive)
        {
            foreach (var g in full.Gallery)
                g.LoadImage();
        }
        else if (full.Gallery.Count > 0)
        {
            var previewItem = full.Gallery.FirstOrDefault(g => g.Featured) ?? full.Gallery[0];
            previewItem.LoadImage();
        }

        foreach (var tm in full.TeamMembers)
        {
            tm.LoadAvatar();
        }

        var memberMap = full.TeamMembers
            .Where(m => !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.Username))
            .GroupBy(m => m.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Username, StringComparer.Ordinal);

        foreach (var v in allVersions)
        {
            if (!string.IsNullOrWhiteSpace(v.AuthorId) && memberMap.TryGetValue(v.AuthorId, out var uname))
                v.AuthorName = uname;
            else
                v.AuthorName = full.Author ?? fallbackAuthor ?? "";
        }
    }

    public static void PopulateVersionAndPlatformFilters(
        IReadOnlyList<ModrinthProjectVersion> allVersions,
        ModrinthFullProject projectMetadata,
        GameVersionFilterViewModel gameVersionFilter,
        ObservableCollection<FilterCheckItem> platformFilterItems,
        string? autoSelectGameVersion,
        string? autoSelectLoaderType,
        Action onPlatformSelectionChanged,
        out IReadOnlyList<string> filterGameVersions,
        out IReadOnlyList<string> filterPlatforms,
        out string selectedFilterPlatform)
    {
        var actualVersions = (allVersions.Count > 0
            ? allVersions.SelectMany(v => v.GameVersions ?? Array.Empty<string>())
            : (projectMetadata.GameVersions ?? Array.Empty<string>()))
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct();
        filterGameVersions = CatalogMergeHelper.SortGameVersionsDesc(actualVersions);
        gameVersionFilter.SetVersions(actualVersions);

        var actualLoaders = (allVersions.Count > 0
            ? allVersions.SelectMany(v => v.Loaders ?? Array.Empty<string>())
            : (projectMetadata.Loaders ?? Array.Empty<string>()))
            .Select(ModrinthProjectVersion.FormatPlatformName)
            .Where(p => !string.IsNullOrWhiteSpace(p) && !p.Equals("All platforms", StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .OrderBy(p => p)
            .ToList();

        var platforms = new List<string> { "All platforms" };
        platforms.AddRange(actualLoaders);
        filterPlatforms = platforms;

        if (!string.IsNullOrWhiteSpace(autoSelectGameVersion))
        {
            SelectMatchingGameVersions(gameVersionFilter, [autoSelectGameVersion]);
        }

        string? matchingPlatform = null;
        if (!string.IsNullOrWhiteSpace(autoSelectLoaderType))
        {
            var loaderName = ModrinthFullProject.FormatPlatformName(autoSelectLoaderType);
            matchingPlatform = actualLoaders.FirstOrDefault(p => p.Equals(loaderName, StringComparison.OrdinalIgnoreCase));
        }

        selectedFilterPlatform = matchingPlatform ?? "All platforms";

        platformFilterItems.Clear();
        foreach (var p in actualLoaders)
        {
            var isSel = matchingPlatform != null && p.Equals(matchingPlatform, StringComparison.OrdinalIgnoreCase);
            var item = new FilterCheckItem { Name = p, IsSelected = isSel };
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(FilterCheckItem.IsSelected))
                {
                    onPlatformSelectionChanged();
                }
            };
            platformFilterItems.Add(item);
        }
    }

    internal static void SelectMatchingGameVersions(
        GameVersionFilterViewModel gameVersionFilter,
        IReadOnlyCollection<string>? desiredVersions)
    {
        if (desiredVersions == null || desiredVersions.Count == 0) return;
        var wanted = desiredVersions
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return;

        bool any = false;
        foreach (var item in gameVersionFilter.Items)
        {
            if (wanted.Contains(item.Name))
            {
                item.IsSelected = true;
                any = true;
            }
        }
        if (any)
            gameVersionFilter.NotifySelectionState();
    }
}
