using System;
using System.Collections.Generic;
using System.Linq;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Services;

/// <summary>
/// Strictly bounded in-memory cache storing lightweight metadata for only the first
/// visible page (one complete batch per category, zero bitmaps or full details) so
/// switching catalog category tabs displays content immediately during horizontal swipes.
/// </summary>
public static class CatalogFirstPageCache
{
    private const int MaxEntries = 8;
    private static readonly TimeSpan EntryTtl = TimeSpan.FromMinutes(10);

    internal sealed record Entry(IReadOnlyList<CatalogHit> Cards, CatalogCursor Modrinth,
        CatalogCursor CurseForge, DateTimeOffset CreatedUtc);

    private static readonly object SyncLock = new();
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> LruOrder = new();

    internal static bool TryGet(string key, out Entry? entry)
    {
        lock (SyncLock)
        {
            if (Entries.TryGetValue(key, out var found))
            {
                if (DateTimeOffset.UtcNow - found.CreatedUtc <= EntryTtl)
                {
                    LruOrder.Remove(key);
                    LruOrder.Add(key);
                    entry = found;
                    return true;
                }

                Entries.Remove(key);
                LruOrder.Remove(key);
            }
        }

        entry = null;
        return false;
    }

    internal static void Set(string key, IReadOnlyList<CatalogHit> cards, CatalogCursor mr, CatalogCursor cf)
    {
        if (string.IsNullOrWhiteSpace(key) || cards.Count == 0) return;
        var entry = new Entry(cards.ToArray(), mr, cf, DateTimeOffset.UtcNow);
        lock (SyncLock)
        {
            Entries[key] = entry;
            LruOrder.Remove(key);
            LruOrder.Add(key);

            while (LruOrder.Count > MaxEntries)
            {
                var oldest = LruOrder[0];
                LruOrder.RemoveAt(0);
                Entries.Remove(oldest);
            }
        }
    }

    internal static CatalogHit Snapshot(ModrinthProjectItemViewModel item) => new()
    {
        ProjectId = item.ProjectId, Source = item.Source, Origin = item.Origin, Title = item.Title, Slug = item.Slug,
        ProjectType = item.ProjectType, IconUrl = item.IconUrl, GameVersions = item.GameVersions,
        Loaders = item.Loaders, Categories = item.Categories, Author = item.Author,
        Description = item.Description, Downloads = item.Downloads, Created = item.Created, Updated = item.Updated, Follows = item.Follows
    };

    internal static ModrinthProjectItemViewModel Materialize(CatalogHit c) => new()
    {
        Source = c.Source,
        Origin = c.Origin,
        ProjectId = c.ProjectId,
        Slug = c.Slug,
        Title = c.Title,
        Author = c.Author,
        Description = c.Description,
        Downloads = c.Downloads,
        Follows = c.Follows,
        IconUrl = c.IconUrl,
        GameVersions = c.GameVersions,
        Categories = c.Categories,
        Loaders = c.Loaders,
        Created = c.Created,
        Updated = c.Updated,
        ProjectType = c.ProjectType
    };

    public static void Clear()
    {
        lock (SyncLock)
        {
            Entries.Clear();
            LruOrder.Clear();
        }
    }
}
