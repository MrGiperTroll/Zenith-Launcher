using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

internal sealed record CatalogQuery(ContentSource Source, string ProjectType, string Sort, string Text,
    string Version, IReadOnlyList<string> Versions, string Category, string[] Loaders, string CurseForgeLoader)
{
    internal string CacheKey => $"mp|{Source}|{ProjectType}|{Sort}|{Text.Trim()}|{(Versions.Count > 0 ? string.Join(",", Versions) : Version)}|{Category}|{string.Join(",", Loaders)}";
}

// One pair of raw cursors per reload. A stale request cannot advance its replacement.
internal sealed class CatalogSearchSession(CatalogQuery query, Func<string>? apiKey,
    Func<ContentSource, int, CancellationToken, Task<CatalogPage?>>? pageReader = null)
{
    private const int PageSize = 20;
    private CatalogCursor _mrCursor = new(0, query.Source != ContentSource.CurseForge && query.ProjectType != "world");
    private CatalogCursor _cfCursor = new(0, query.Source != ContentSource.Modrinth || query.ProjectType == "world");
    internal bool HasMore => _mrCursor.HasMore || _cfCursor.HasMore;

    internal IReadOnlyList<CatalogHit>? RestoreFirstPage()
    {
        if (!CatalogFirstPageCache.TryGet(query.CacheKey, out var cached) || cached == null) return null;
        _mrCursor = cached.Modrinth;
        _cfCursor = cached.CurseForge;
        return cached.Cards;
    }

    private async Task<CatalogPage?> ReadPageAsync(ContentSource source, CatalogCursor cursor, CancellationToken token)
    {
        if (!cursor.HasMore) return null;
        if (pageReader != null) return await pageReader(source, cursor.Offset, token);
        if (source == ContentSource.CurseForge)
        {
            var cf = await CurseForgeApiService.SearchProjectsAsync(query.Text, query.ProjectType,
                query.Version, query.CurseForgeLoader, cursor.Offset, PageSize, query.Sort,
                apiKey?.Invoke() ?? "", token);
            return cf == null ? null : new(cf.Hits, cf.Consumed, cf.TotalHits);
        }
        var category = query.Category == "exploration" ? "adventure" : query.Category;
        var mr = await ModrinthApiService.SearchAsync(query.Text, query.Version, query.Loaders,
            query.ProjectType, CatalogMergeHelper.MapSortToModrinth(query.Sort),
            string.IsNullOrWhiteSpace(category) ? Array.Empty<string>() : new[] { category },
            cursor.Offset, PageSize, token, query.Versions);
        return mr == null ? null : new(mr.Hits, mr.Consumed, mr.TotalHits);
    }

    internal async Task<(IReadOnlyList<CatalogHit> Hits, bool Failed)> NextAsync(
        IEnumerable<CatalogHit> existing, bool firstPage, CancellationToken token)
    {
        // Skip fully filtered batches: no visible row could trigger another scroll.
        while (HasMore)
        {
            token.ThrowIfCancellationRequested();
            var pages = await Task.WhenAll(ReadPageAsync(ContentSource.Modrinth, _mrCursor, token),
                ReadPageAsync(ContentSource.CurseForge, _cfCursor, token)).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            var mr = pages[0];
            var cf = pages[1];
            bool failed = (_mrCursor.HasMore && mr == null) || (_cfCursor.HasMore && cf == null);
            var hits = CatalogMergeHelper.MergeProjectResults(mr?.Hits, cf?.Hits, query.Sort,
                existing, query.Source == ContentSource.All);
            _mrCursor = _mrCursor.Advance(mr);
            _cfCursor = _cfCursor.Advance(cf);
            if (hits.Count == 0 && HasMore && !failed) continue;
            if (!failed && firstPage) CatalogFirstPageCache.Set(query.CacheKey, hits, _mrCursor, _cfCursor);
            return (hits, failed);
        }
        return ([], false);
    }
}
