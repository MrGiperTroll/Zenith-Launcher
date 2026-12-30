using ZenithLauncher.Models;

namespace ZenithLauncher.ViewModels.Items;

internal static class CatalogCardMapper
{
    internal static ModrinthProjectItemViewModel Materialize(CatalogHit hit) => new()
    {
        Source = hit.Source, Origin = hit.Origin, ProjectId = hit.ProjectId,
        Slug = hit.Slug, Title = hit.Title, Author = hit.Author, Description = hit.Description,
        Downloads = hit.Downloads, Follows = hit.Follows, IconUrl = hit.IconUrl,
        GameVersions = hit.GameVersions, Categories = hit.Categories, Loaders = hit.Loaders,
        Created = hit.Created, Updated = hit.Updated, ProjectType = hit.ProjectType
    };
}