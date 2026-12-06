using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Services.Catalog;

/// <summary>
/// Shared catalog helpers for result merging, deduplication, version sorting,
/// filtering, and timeline pagination used across Modpacks and Content browsers.
/// </summary>
public static class CatalogMergeHelper
{
    public static string NormalizeKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var cleaned = Regex.Replace(text, @"\s*[\(\[].*?[\)\]]", "");
        var chars = cleaned.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray();
        return new string(chars);
    }

    public static List<ModrinthProjectItemViewModel> DeduplicateProjects(IEnumerable<ModrinthProjectItemViewModel> items)
    {
        var result = new List<ModrinthProjectItemViewModel>();
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in items)
        {
            if (p == null) continue;
            var titleKey = NormalizeKey(p.Title);
            var slugKey = NormalizeKey(p.Slug);

            if (!string.IsNullOrEmpty(p.ProjectId) && !seenIds.Add(p.ProjectId))
                continue;

            bool duplicate = false;
            if (!string.IsNullOrEmpty(titleKey) && !seenTitles.Add(titleKey))
                duplicate = true;

            if (!string.IsNullOrEmpty(slugKey) && !seenSlugs.Add(slugKey))
                duplicate = true;

            if (!duplicate)
                result.Add(p);
        }
        return result;
    }

    public static List<ModrinthProjectItemViewModel> MergeProjectResults(
        IReadOnlyList<ModrinthProjectItemViewModel>? mrHits,
        IReadOnlyList<ModrinthProjectItemViewModel>? cfHits,
        ContentSortOption sortOption)
    {
        return MergeProjectResults(mrHits, cfHits, sortOption switch
        {
            ContentSortOption.Downloads => "Downloads",
            ContentSortOption.Newest => "Newest",
            ContentSortOption.RecentlyUpdated => "Recently Updated",
            _ => "Relevance"
        });
    }

    public static List<ModrinthProjectItemViewModel> MergeProjectResults(
        IReadOnlyList<ModrinthProjectItemViewModel>? mrHits,
        IReadOnlyList<ModrinthProjectItemViewModel>? cfHits,
        string sortOption)
    {
        var mrList = mrHits ?? Array.Empty<ModrinthProjectItemViewModel>();
        var cfList = cfHits ?? Array.Empty<ModrinthProjectItemViewModel>();

        List<ModrinthProjectItemViewModel> combined;
        if (string.Equals(sortOption, "Downloads", StringComparison.OrdinalIgnoreCase))
        {
            combined = mrList.Concat(cfList).OrderByDescending(p => p.Downloads).ToList();
        }
        else if (string.Equals(sortOption, "Newest", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(sortOption, "Recently Updated", StringComparison.OrdinalIgnoreCase))
        {
            combined = mrList.Concat(cfList).OrderByDescending(p => p.Updated).ToList();
        }
        else
        {
            combined = new List<ModrinthProjectItemViewModel>();
            int max = Math.Max(mrList.Count, cfList.Count);
            for (int i = 0; i < max; i++)
            {
                if (i < mrList.Count) combined.Add(mrList[i]);
                if (i < cfList.Count) combined.Add(cfList[i]);
            }
        }

        return DeduplicateProjects(combined);
    }

    public static void AppendDeduplicatedMergedResults(
        ObservableCollection<ModrinthProjectItemViewModel> target,
        IEnumerable<ModrinthProjectItemViewModel> merged,
        Action<ModrinthProjectItemViewModel>? onAdded = null)
    {
        var existingIds = target.Select(r => r.ProjectId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingTitles = target.Select(r => NormalizeKey(r.Title)).Where(k => !string.IsNullOrEmpty(k)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingSlugs = target.Select(r => NormalizeKey(r.Slug)).Where(k => !string.IsNullOrEmpty(k)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var p in merged)
        {
            var tKey = NormalizeKey(p.Title);
            var sKey = NormalizeKey(p.Slug);
            if (existingIds.Add(p.ProjectId) &&
                (string.IsNullOrEmpty(tKey) || existingTitles.Add(tKey)) &&
                (string.IsNullOrEmpty(sKey) || existingSlugs.Add(sKey)))
            {
                target.Add(p);
                onAdded?.Invoke(p);
            }
        }
    }

    public static void AppendDistinctById(
        ObservableCollection<ModrinthProjectItemViewModel> target,
        IEnumerable<ModrinthProjectItemViewModel> hits,
        Action<ModrinthProjectItemViewModel>? onAdded = null)
    {
        var existing = target.Select(r => r.ProjectId).ToHashSet();
        foreach (var p in hits)
        {
            if (existing.Add(p.ProjectId))
            {
                target.Add(p);
                onAdded?.Invoke(p);
            }
        }
    }

    public static List<string> SortGameVersionsDesc(IEnumerable<string>? rawVersions)
    {
        if (rawVersions == null) return new() { "All versions" };
        var distinct = rawVersions
            .Where(v => !string.IsNullOrWhiteSpace(v) && !v.Equals("All versions", StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .ToList();

        distinct.Sort((a, b) =>
        {
            var keyA = GetVersionSortKey(a);
            var keyB = GetVersionSortKey(b);
            if (keyA.rank != keyB.rank) return keyB.rank.CompareTo(keyA.rank);

            int max = Math.Min(keyA.numbers.Count, keyB.numbers.Count);
            for (int i = 0; i < max; i++)
            {
                if (keyA.numbers[i] != keyB.numbers[i])
                    return keyB.numbers[i].CompareTo(keyA.numbers[i]);
            }
            return keyB.numbers.Count.CompareTo(keyA.numbers.Count);
        });

        var result = new List<string> { "All versions" };
        result.AddRange(distinct);
        return result;
    }

    private static (int rank, List<int> numbers) GetVersionSortKey(string v)
    {
        var clean = v.Trim().ToLowerInvariant();
        int rank = 2;
        if (clean.StartsWith("b") || clean.Contains("beta"))
        {
            rank = 1;
            clean = Regex.Replace(clean, @"^[b_]+", "");
        }
        else if (clean.StartsWith("a") || clean.Contains("alpha"))
        {
            rank = 0;
            clean = Regex.Replace(clean, @"^[a_]+", "");
        }

        var nums = new List<int>();
        var parts = Regex.Split(clean, @"[^0-9]+");
        foreach (var p in parts)
        {
            if (int.TryParse(p, out int n))
                nums.Add(n);
        }
        return (rank, nums);
    }

    public static double ParseVersionString(string v)
    {
        var digits = new string(v.Where(c => char.IsDigit(c) || c == '.').ToArray());
        var parts = digits.Split('.', StringSplitOptions.RemoveEmptyEntries);
        double result = 0;
        foreach (var p in parts)
            if (int.TryParse(p, out var n)) result = result * 1000 + n;
        return result;
    }

    public static IReadOnlyList<string> BuildCompatibilityVersions(
        IEnumerable<string>? projectVersions,
        string? contextGameVersion,
        bool pinContextVersionFirst)
    {
        var list = (projectVersions ?? Array.Empty<string>()).ToList();
        if (!string.IsNullOrWhiteSpace(contextGameVersion) &&
            !list.Contains(contextGameVersion, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(contextGameVersion);
        }

        var sorted = list.OrderByDescending(ParseVersionString).ToList();
        if (pinContextVersionFirst && !string.IsNullOrWhiteSpace(contextGameVersion))
        {
            var idx = sorted.FindIndex(v => string.Equals(v, contextGameVersion, StringComparison.OrdinalIgnoreCase));
            if (idx > 0)
            {
                var item = sorted[idx];
                sorted.RemoveAt(idx);
                sorted.Insert(0, item);
            }
        }
        return sorted;
    }

    public static string[] MapLoaders(string? loader) => (loader ?? "").Trim().ToLowerInvariant() switch
    {
        "fabric" => new[] { "fabric" },
        "forge" => new[] { "forge" },
        "neoforge" => new[] { "neoforge" },
        "quilt" => new[] { "quilt" },
        _ => Array.Empty<string>()
    };

    public static string MapSortToModrinth(ContentSortOption sort) => sort switch
    {
        ContentSortOption.Downloads => "downloads",
        ContentSortOption.Newest => "newest",
        ContentSortOption.RecentlyUpdated => "updated",
        _ => "relevance"
    };

    public static string MapSortToModrinth(string? sort) => sort switch
    {
        "Downloads" => "downloads",
        "Newest" => "newest",
        "Recently Updated" => "updated",
        _ => "relevance"
    };

    public static bool MatchesCurseForgeCategory(ModrinthProjectItemViewModel project, IReadOnlyList<string>? categoryTags)
    {
        if (categoryTags == null || categoryTags.Count == 0) return true;
        if (categoryTags.All(t => string.Equals(t, "All", StringComparison.OrdinalIgnoreCase))) return true;
        if (project.Categories == null || project.Categories.Length == 0) return false;

        foreach (var tag in categoryTags)
        {
            if (string.IsNullOrWhiteSpace(tag) || string.Equals(tag, "All", StringComparison.OrdinalIgnoreCase)) continue;
            var cleanTag = tag.Trim().ToLowerInvariant();

            foreach (var c in project.Categories)
            {
                var cleanC = c.Trim().ToLowerInvariant();
                if (cleanC.Contains(cleanTag) || cleanTag.Contains(cleanC)) return true;

                if (cleanTag == "realistic" && (cleanC.Contains("photo") || cleanC.Contains("realistic"))) return true;
                if (cleanTag is "vanilla" or "vanilla-like" && cleanC.Contains("vanilla")) return true;
                if (cleanTag == "performance" && (cleanC.Contains("performance") || cleanC.Contains("optimiz"))) return true;
                if (cleanTag == "utility" && (cleanC.Contains("utility") || cleanC.Contains("tool") || cleanC.Contains("addon"))) return true;
                if (cleanTag == "tweaks" && (cleanC.Contains("tweak") || cleanC.Contains("misc"))) return true;
            }
        }
        return false;
    }

    public static List<ModrinthProjectVersion> FilterVersions(
        IReadOnlyList<ModrinthProjectVersion>? allVersions,
        GameVersionFilterViewModel gameVersionFilter,
        string selectedFilterGameVersion,
        bool showAllVersions,
        string? fallbackGameVersion,
        IEnumerable<FilterCheckItem> platformFilterItems,
        string selectedFilterPlatform,
        string versionFilter)
    {
        if (allVersions == null || allVersions.Count == 0) return new();
        var filtered = (IEnumerable<ModrinthProjectVersion>)allVersions;

        var selectedVersions = gameVersionFilter.SelectedVersions;
        if (selectedVersions.Count > 0)
        {
            filtered = filtered.Where(v => v.GameVersions != null && v.GameVersions.Any(gv =>
                selectedVersions.Contains(gv, StringComparer.OrdinalIgnoreCase)));
        }
        else if (!string.IsNullOrWhiteSpace(selectedFilterGameVersion) &&
                 !selectedFilterGameVersion.Equals("All versions", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(v => v.GameVersions != null && v.GameVersions.Any(gv =>
                gv != null && gv.Equals(selectedFilterGameVersion, StringComparison.OrdinalIgnoreCase)));
        }
        else if (!gameVersionFilter.ShowAllVersions && !showAllVersions && !string.IsNullOrWhiteSpace(fallbackGameVersion))
        {
            filtered = filtered.Where(v => v.GameVersions != null && v.GameVersions.Any(gv =>
                gv != null && gv.Contains(fallbackGameVersion, StringComparison.OrdinalIgnoreCase)));
        }

        var selectedPlatforms = platformFilterItems.Where(p => p.IsSelected).Select(p => p.Name).ToList();
        if (selectedPlatforms.Count > 0)
        {
            filtered = filtered.Where(v => v.Loaders != null && v.Loaders.Any(l =>
                selectedPlatforms.Any(sp => sp.Equals(ModrinthProjectVersion.FormatPlatformName(l), StringComparison.OrdinalIgnoreCase))));
        }
        else if (!string.IsNullOrWhiteSpace(selectedFilterPlatform) &&
                 !selectedFilterPlatform.Equals("All platforms", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(v => v.Loaders != null && v.Loaders.Any(l => l != null &&
                ModrinthProjectVersion.FormatPlatformName(l).Equals(selectedFilterPlatform, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(versionFilter))
        {
            var q = versionFilter.ToLowerInvariant();
            filtered = filtered.Where(v =>
                (v.Name != null && v.Name.ToLowerInvariant().Contains(q)) ||
                (v.VersionNumber != null && v.VersionNumber.ToLowerInvariant().Contains(q)));
        }

        return filtered.ToList();
    }

    public static List<ModrinthProjectVersion> GetPagedVersions(
        IReadOnlyList<ModrinthProjectVersion> filtered,
        int currentPage,
        int pageSize)
    {
        int total = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)pageSize));
        int cur = currentPage;
        if (cur > total) cur = total;
        if (cur < 1) cur = 1;

        var pageList = filtered.Skip((cur - 1) * pageSize)
                               .Take(pageSize)
                               .ToList();
        for (int i = 0; i < pageList.Count; i++)
        {
            pageList[i].IsFirstInTimeline = (i == 0);
            pageList[i].IsLastInTimeline = (i == pageList.Count - 1);
        }
        return pageList;
    }

    public static List<PaginationPageItem> BuildVersionPageItems(int totalPages, int currentPage)
    {
        var list = new List<PaginationPageItem>();
        if (totalPages <= 7)
        {
            for (int i = 1; i <= totalPages; i++)
            {
                list.Add(new PaginationPageItem
                {
                    PageNumber = i,
                    DisplayText = i.ToString(),
                    IsActive = (i == currentPage),
                    IsEllipsis = false
                });
            }
        }
        else if (currentPage <= 4)
        {
            for (int i = 1; i <= 5; i++)
            {
                list.Add(new PaginationPageItem { PageNumber = i, DisplayText = i.ToString(), IsActive = (i == currentPage) });
            }
            list.Add(new PaginationPageItem { PageNumber = -1, DisplayText = "...", IsEllipsis = true });
            list.Add(new PaginationPageItem { PageNumber = totalPages, DisplayText = totalPages.ToString(), IsActive = (totalPages == currentPage) });
        }
        else if (currentPage >= totalPages - 3)
        {
            list.Add(new PaginationPageItem { PageNumber = 1, DisplayText = "1", IsActive = (1 == currentPage) });
            list.Add(new PaginationPageItem { PageNumber = -1, DisplayText = "...", IsEllipsis = true });
            for (int i = totalPages - 4; i <= totalPages; i++)
            {
                list.Add(new PaginationPageItem { PageNumber = i, DisplayText = i.ToString(), IsActive = (i == currentPage) });
            }
        }
        else
        {
            list.Add(new PaginationPageItem { PageNumber = 1, DisplayText = "1", IsActive = (1 == currentPage) });
            list.Add(new PaginationPageItem { PageNumber = -1, DisplayText = "...", IsEllipsis = true });
            list.Add(new PaginationPageItem { PageNumber = currentPage - 1, DisplayText = (currentPage - 1).ToString(), IsActive = false });
            list.Add(new PaginationPageItem { PageNumber = currentPage, DisplayText = currentPage.ToString(), IsActive = true });
            list.Add(new PaginationPageItem { PageNumber = currentPage + 1, DisplayText = (currentPage + 1).ToString(), IsActive = false });
            list.Add(new PaginationPageItem { PageNumber = -1, DisplayText = "...", IsEllipsis = true });
            list.Add(new PaginationPageItem { PageNumber = totalPages, DisplayText = totalPages.ToString(), IsActive = (totalPages == currentPage) });
        }
        return list;
    }
}
