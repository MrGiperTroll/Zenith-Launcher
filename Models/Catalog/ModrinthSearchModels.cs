using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ZenithLauncher.Models;

public class PaginationPageItem
{
    public int PageNumber { get; init; }
    public string DisplayText { get; init; } = "";
    public bool IsActive { get; init; }
    public bool IsEllipsis { get; init; }
    public bool IsClickable => !IsActive && !IsEllipsis;
}

public partial class FilterCheckItem : ObservableObject
{
    public string Name { get; init; } = "";

    [ObservableProperty]
    private bool _isSelected;
}

public sealed record CatalogOrigin(string ProviderId, string DisplayName, string ProjectId, string ProjectUrl, long Generation);

public sealed class CatalogHit
{
    public CatalogOrigin? Origin { get; init; }
    public ContentSource Source { get; init; } = ContentSource.Modrinth;
    public string ProjectId { get; init; } = "";
    public string Slug { get; init; } = "";
    public string Title { get; init; } = "";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public long Downloads { get; init; }
    public long Follows { get; init; }
    public string IconUrl { get; init; } = "";
    public string[] GameVersions { get; init; } = Array.Empty<string>();
    public string[] Categories { get; init; } = Array.Empty<string>();
    public string[] Loaders { get; init; } = Array.Empty<string>();
    public DateTime Created { get; init; }
    public DateTime Updated { get; init; }
    public string ProjectType { get; init; } = "mod";
}

public sealed record CatalogPage(IReadOnlyList<CatalogHit> Hits, int Consumed, int Total);

internal readonly record struct CatalogCursor(int Offset, bool HasMore)
{
    public CatalogCursor Advance(CatalogPage? page)
    {
        if (page == null) return this;
        int next = Offset + page.Consumed;
        return new(next, page.Consumed > 0 && next < page.Total);
    }
}
