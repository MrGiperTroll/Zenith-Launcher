using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

public sealed record CatalogQuery(ContentSource Source, string ProjectType, string Sort, string Text,
    string Version, IReadOnlyList<string> Versions, string Category, string[] Loaders, string CurseForgeLoader,
    string? ProviderId = null)
{
    internal string CacheKey => $"mp|{Source}|{ProjectType}|{Sort}|{Text.Trim()}|{(Versions.Count > 0 ? string.Join(",", Versions) : Version)}|{Category}|{string.Join(",", Loaders)}";
}

public interface ICatalogSearchService
{
    Task<CatalogPage?> SearchAsync(CatalogQuery query, int offset, int limit, CancellationToken token);
}

internal sealed class CatalogSearchService(ContentProviders? providers, Func<string>? apiKey) : ICatalogSearchService
{
    public async Task<CatalogPage?> SearchAsync(CatalogQuery query, int offset, int limit, CancellationToken token)
    {
        if (query.Source == ContentSource.Plugin)
        {
            if (providers == null || query.ProviderId == null) return null;
            return await providers.SearchAsync(query.ProviderId, new(query.Text, query.ProjectType, query.Sort,
                query.Version, query.Versions.ToArray(), query.Loaders.ToArray(), query.Category, offset, limit), token);
        }
        if (query.Source == ContentSource.CurseForge)
        {
            var cf = await CurseForgeApiService.SearchProjectsAsync(query.Text, query.ProjectType,
                query.Version, query.CurseForgeLoader, offset, limit, query.Sort,
                apiKey?.Invoke() ?? "", token);
            return cf == null ? null : new(cf.Hits, cf.Consumed, cf.TotalHits);
        }
        var category = query.Category == "exploration" ? "adventure" : query.Category;
        var mr = await ModrinthApiService.SearchAsync(query.Text, query.Version, query.Loaders,
            query.ProjectType, CatalogMergeHelper.MapSortToModrinth(query.Sort),
            string.IsNullOrWhiteSpace(category) ? Array.Empty<string>() : new[] { category },
            offset, limit, token, query.Versions);
        return mr == null ? null : new(mr.Hits, mr.Consumed, mr.TotalHits);
    }
}

// Cursors belong to one reload. Only the two built-in cursors are persisted by the first-page cache.
internal sealed class CatalogSearchSession(CatalogQuery query, Func<string>? apiKey,
    Func<ContentSource, int, CancellationToken, Task<CatalogPage?>>? pageReader = null,
    ContentProviders? providers = null, ICatalogSearchService? search = null,
    TimeSpan? sourceTimeout = null)
{
    private static readonly TimeSpan DefaultSourceTimeout = TimeSpan.FromSeconds(15);
    private const int MaxEmptyBatches = 4;
    private readonly ICatalogSearchService _search = search ?? new CatalogSearchService(providers, apiKey);
    private readonly TimeSpan _sourceTimeout = sourceTimeout ?? DefaultSourceTimeout;
    private CatalogCursor _mrCursor = new(0, query.Source is ContentSource.All or ContentSource.Modrinth && query.ProjectType != "world");
    private CatalogCursor _cfCursor = new(0, query.Source is ContentSource.All or ContentSource.CurseForge || query.Source == ContentSource.Modrinth && query.ProjectType == "world");
    private readonly Dictionary<string, CatalogCursor> _custom = (providers?.Sources ?? [])
        .Where(p => query.ProjectType is "mod" or "modpack" && (query.Source == ContentSource.All ||
            query.Source == ContentSource.Plugin && p.Id == query.ProviderId))
        .ToDictionary(p => p.Id, _ => new CatalogCursor(0, true));
    internal bool HasMore => _mrCursor.HasMore || _cfCursor.HasMore || _custom.Values.Any(c => c.HasMore);

    internal IReadOnlyList<CatalogHit>? RestoreFirstPage()
    {
        if (_custom.Count != 0 || !CatalogFirstPageCache.TryGet(query.CacheKey, out var cached) || cached == null) return null;
        _mrCursor = cached.Modrinth;
        _cfCursor = cached.CurseForge;
        return cached.Cards;
    }

    private async Task<CatalogPage?> ReadPageAsync(ContentSource source, CatalogCursor cursor, CancellationToken token, string? id = null)
    {
        if (!cursor.HasMore) return null;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (_sourceTimeout > TimeSpan.Zero && _sourceTimeout != Timeout.InfiniteTimeSpan)
            timeoutCts.CancelAfter(_sourceTimeout);
        var requestToken = timeoutCts.Token;
        try
        {
            var task = pageReader != null && id == null
                ? pageReader(source, cursor.Offset, requestToken)
                : _search.SearchAsync(query with { Source = source, ProviderId = id }, cursor.Offset, 20, requestToken);
            return await task.WaitAsync(requestToken);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Catalog:{id ?? source.ToString()}] Search failed: {ex.Message}");
            return null;
        }
    }

    internal async Task<(IReadOnlyList<CatalogHit> Hits, bool Failed)> NextAsync(
        IEnumerable<CatalogHit> existing, bool firstPage, CancellationToken token)
    {
        // Skip fully filtered batches: no visible row could trigger another scroll.
        int emptyBatches = 0;
        while (HasMore)
        {
            token.ThrowIfCancellationRequested();
            var ids = _custom.Keys.ToArray();
            var requests = new List<Task<CatalogPage?>> { ReadPageAsync(ContentSource.Modrinth, _mrCursor, token),
                ReadPageAsync(ContentSource.CurseForge, _cfCursor, token) };
            requests.AddRange(ids.Select(id => ReadPageAsync(ContentSource.Plugin, _custom[id], token, id)));
            var pages = await Task.WhenAll(requests).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            var mr = pages[0];
            var cf = pages[1];
            bool failed = (_mrCursor.HasMore && mr == null) || (_cfCursor.HasMore && cf == null);
            var hits = CatalogMergeHelper.MergeProjectResults(mr?.Hits, cf?.Hits, query.Sort,
                existing, query.Source == ContentSource.All);
            for (int i = 0; i < ids.Length; i++)
            {
                var id = ids[i];
                var page = pages[i + 2];
                if (!_custom[id].HasMore) continue;
                failed |= page == null;
                _custom[id] = _custom[id].Advance(page);
                if (page != null)
                    hits = CatalogMergeHelper.MergeProjectResults(hits, page.Hits, query.Sort, existing, false);
            }
            _mrCursor = _mrCursor.Advance(mr);
            _cfCursor = _cfCursor.Advance(cf);
            if (hits.Count == 0 && HasMore && !failed && ++emptyBatches < MaxEmptyBatches) continue;
            if (!failed && firstPage && _custom.Count == 0) CatalogFirstPageCache.Set(query.CacheKey, hits, _mrCursor, _cfCursor);
            return (hits, failed);
        }
        return ([], false);
    }
}
