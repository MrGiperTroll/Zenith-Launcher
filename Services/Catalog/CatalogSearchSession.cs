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
        => (await SearchWithErrorAsync(query, offset, limit, token)).Page;

    internal async Task<(CatalogPage? Page, string? Error)> SearchWithErrorAsync(CatalogQuery query, int offset, int limit, CancellationToken token)
    {
        if (query.Source == ContentSource.Plugin)
        {
            if (providers == null || query.ProviderId == null) return (null, null);
            var p = await providers.SearchAsync(query.ProviderId, new(query.Text, query.ProjectType, query.Sort,
                query.Version, query.Versions.ToArray(), query.Loaders.ToArray(), query.Category, offset, limit), token);
            return (p, null);
        }
        if (query.Source == ContentSource.CurseForge)
        {
            var (cf, err) = await CurseForgeApiService.SearchProjectsWithErrorAsync(query.Text, query.ProjectType,
                query.Version, query.CurseForgeLoader, offset, limit, query.Sort,
                apiKey?.Invoke() ?? "", token, query.Versions, query.Loaders);
            return (cf == null ? null : new(cf.Hits, cf.Consumed, cf.TotalHits), err);
        }
        var category = query.Category == "exploration" ? "adventure" : query.Category;
        var mr = await ModrinthApiService.SearchAsync(query.Text, query.Version, query.Loaders,
            query.ProjectType, CatalogMergeHelper.MapSortToModrinth(query.Sort),
            string.IsNullOrWhiteSpace(category) ? Array.Empty<string>() : new[] { category },
            offset, limit, token, query.Versions);
        return (mr == null ? null : new(mr.Hits, mr.Consumed, mr.TotalHits), null);
    }
}

// Cursors belong to one reload. Only the two built-in cursors are persisted by the first-page cache.
internal sealed class CatalogSearchSession(CatalogQuery query, Func<string>? apiKey,
    Func<ContentSource, int, CancellationToken, Task<CatalogPage?>>? pageReader = null,
    ContentProviders? providers = null, ICatalogSearchService? search = null,
    TimeSpan? sourceTimeout = null)
{
    private static readonly TimeSpan DefaultSourceTimeout = TimeSpan.FromSeconds(8);
    private const int MaxEmptyBatches = 4;
    private readonly ICatalogSearchService _search = search ?? new CatalogSearchService(providers, apiKey);
    private readonly TimeSpan _sourceTimeout = sourceTimeout ?? DefaultSourceTimeout;
    private CatalogCursor _mrCursor = new(0, query.Source is ContentSource.All or ContentSource.Modrinth && query.ProjectType != "world");
    private CatalogCursor _cfCursor = new(0, query.Source is ContentSource.All or ContentSource.CurseForge);
    private readonly Dictionary<string, CatalogCursor> _custom = (providers?.Sources ?? [])
        .Where(p => query.ProjectType is "mod" or "modpack" && (query.Source == ContentSource.All ||
            query.Source == ContentSource.Plugin && p.Id == query.ProviderId))
        .ToDictionary(p => p.Id, _ => new CatalogCursor(0, true));
    internal string PresentationKey => BuildPresentationKey(query);
    internal static string BuildPresentationKey(CatalogQuery q) =>
        q.CacheKey + "|" + q.ProviderId + "|" + q.CurseForgeLoader;
    internal bool HasMore => _mrCursor.HasMore || _cfCursor.HasMore || _custom.Values.Any(c => c.HasMore);
    private string? _failureDetail;
    internal string? FailureDetail => Volatile.Read(ref _failureDetail);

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
            CatalogPage? page;
            string? error = null;
            if (pageReader != null && id == null)
            {
                page = await pageReader(source, cursor.Offset, requestToken).WaitAsync(requestToken);
            }
            else if (_search is CatalogSearchService concreteSearch)
            {
                (page, error) = await concreteSearch.SearchWithErrorAsync(
                    query with { Source = source, ProviderId = id }, cursor.Offset, 20, requestToken).WaitAsync(requestToken);
            }
            else
            {
                page = await _search.SearchAsync(
                    query with { Source = source, ProviderId = id }, cursor.Offset, 20, requestToken).WaitAsync(requestToken);
            }
            if (page == null && !string.IsNullOrWhiteSpace(error))
                Volatile.Write(ref _failureDetail, error);
            return page;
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
        IEnumerable<CatalogHit> existing, bool firstPage, CancellationToken token,
        Action<IReadOnlyList<CatalogHit>>? onPartialHits = null)
    {
        // Skip fully filtered batches: no visible row could trigger another scroll.
        int emptyBatches = 0;
        while (HasMore)
        {
            token.ThrowIfCancellationRequested();
            var ids = _custom.Keys.ToArray();
            var sources = new List<(ContentSource Source, string? Id, Task<CatalogPage?> Task)>
            {
                (ContentSource.Modrinth, null, ReadPageAsync(ContentSource.Modrinth, _mrCursor, token)),
                (ContentSource.CurseForge, null, ReadPageAsync(ContentSource.CurseForge, _cfCursor, token))
            };
            foreach (var id in ids)
                sources.Add((ContentSource.Plugin, id, ReadPageAsync(ContentSource.Plugin, _custom[id], token, id)));

            var existingList = existing.ToList();
            var results = new CatalogPage?[sources.Count];
            var emitted = new List<CatalogHit>();
            bool useProgressive = onPartialHits != null && sources.Count > 1;

            if (useProgressive)
            {
                var pending = new Dictionary<Task<CatalogPage?>, int>(sources.Count);
                for (int i = 0; i < sources.Count; i++)
                    pending[sources[i].Task] = i;

                while (pending.Count > 0)
                {
                    var finished = await Task.WhenAny(pending.Keys).WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    var idx = pending[finished];
                    pending.Remove(finished);
                    var page = await finished;
                    results[idx] = page;
                    if (page is not { Hits.Count: > 0 }) continue;

                    var (_, id, _) = sources[idx];
                    var merged = CatalogMergeHelper.MergeProjectResults(
                        page.Hits, null, query.Sort, existingList, query.Source == ContentSource.All && id == null);
                    if (merged.Count == 0) continue;
                    existingList.AddRange(merged);
                    emitted.AddRange(merged);
                    onPartialHits!(merged);
                }
            }
            else
            {
                var pages = await Task.WhenAll(sources.Select(s => s.Task)).WaitAsync(token);
                token.ThrowIfCancellationRequested();
                Array.Copy(pages, results, pages.Length);
            }

            var mr = results[0];
            var cf = results[1];
            bool failed = (_mrCursor.HasMore && mr == null) || (_cfCursor.HasMore && cf == null);
            List<CatalogHit> cacheHits;
            if (useProgressive)
            {
                cacheHits = emitted;
                for (int i = 0; i < ids.Length; i++)
                {
                    var id = ids[i];
                    var page = results[i + 2];
                    if (!_custom[id].HasMore) continue;
                    failed |= page == null;
                    _custom[id] = _custom[id].Advance(page);
                }
            }
            else
            {
                cacheHits = CatalogMergeHelper.MergeProjectResults(mr?.Hits, cf?.Hits, query.Sort,
                    existingList, query.Source == ContentSource.All);
                for (int i = 0; i < ids.Length; i++)
                {
                    var id = ids[i];
                    var page = results[i + 2];
                    if (!_custom[id].HasMore) continue;
                    failed |= page == null;
                    _custom[id] = _custom[id].Advance(page);
                    if (page != null)
                        cacheHits = CatalogMergeHelper.MergeProjectResults(cacheHits, page.Hits, query.Sort, existingList, false);
                }
            }

            _mrCursor = _mrCursor.Advance(mr);
            _cfCursor = _cfCursor.Advance(cf);
            if (cacheHits.Count == 0 && HasMore && !failed && ++emptyBatches < MaxEmptyBatches) continue;
            if (!failed && firstPage && _custom.Count == 0) CatalogFirstPageCache.Set(query.CacheKey, cacheHits, _mrCursor, _cfCursor);
            return (useProgressive ? [] : cacheHits, failed);
        }
        return ([], false);
    }
}
