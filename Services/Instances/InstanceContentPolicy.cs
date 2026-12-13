using System;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Instances;

internal static class InstanceContentPolicy
{
    public static bool SupportsMods(string? loader) =>
        loader?.Trim().ToLowerInvariant() is "fabric" or "forge" or "neoforge" or "quilt";

    public static bool SupportsShaders(string? loader) =>
        !string.Equals(loader?.Trim(), "Vanilla", StringComparison.OrdinalIgnoreCase);

    public static string ProjectType(string? tab, string? loader) => tab switch
    {
        "Resource Packs" => "resourcepack",
        "Shader Packs" => "shader",
        "Data Packs" => "datapack",
        _ => SupportsMods(loader) ? "mod" : "resourcepack"
    };

    public static async Task<string?> FindProjectAsync(string query, string version)
    {
        var result = await ModrinthApiService.SearchAsync(query, version, Array.Empty<string>(), 0, 1);
        return result?.Hits.Count > 0 ? result.Hits[0].ProjectId : null;
    }
}
