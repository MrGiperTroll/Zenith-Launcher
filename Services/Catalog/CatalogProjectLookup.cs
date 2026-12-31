using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

internal static class CatalogProjectLookup
{
    internal static async Task LoadIconAsync(string url, Action<byte[]?> apply)
    {
        byte[]? bytes;
        try { bytes = await ModrinthApiService.GetIconAsync(url); }
        catch { bytes = null; } // A missing thumbnail must not fail the page or leave it loading forever.
        try { apply(bytes); }
        catch { } // The card may have been retired.
    }

    internal static async Task<(ModrinthFullProject? Project, bool Installed)> FindAsync(string projectId,
        Func<(InstanceModel? Target, string World)> currentContext, CancellationToken token = default)
    {
        var full = await ModrinthApiService.GetFullProjectAsync(projectId, token);
        if (full == null) return (null, false);
        var (target, world) = currentContext();
        return (full, target != null && ContentInstalledRegistry.IsMarkedInstalled(target.Path,
            ResolveTargetContentType(full.ProjectType), world, full.Id));
    }

    internal static async Task<List<ModrinthProjectVersion>> VersionsAsync(string projectId, ModrinthFullProject full,
        CancellationToken token = default)
    {
        var versions = await ModrinthApiService.GetProjectVersionsAsync(projectId, cancellationToken: token);
        var memberMap = full.TeamMembers?
            .Where(m => !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.Username))
            .GroupBy(m => m.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Username, StringComparer.Ordinal) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var v in versions)
        {
            v.AuthorName = !string.IsNullOrWhiteSpace(v.AuthorId) && memberMap.TryGetValue(v.AuthorId, out var uname)
                ? uname
                : full.Author;
        }
        return versions;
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
}
