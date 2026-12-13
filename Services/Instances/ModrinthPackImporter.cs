using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Instances;

/// <summary>
/// Imports Modrinth modpacks (.mrpack archives and extracted modrinth.index.json folders).
/// </summary>
internal static class ModrinthPackImporter
{
    public static bool TryReadArchive(ZipArchive archive, string zipPath, string initialName, out FoundInstance? result)
    {
        result = null;
        var mrEntry = archive.Entries.FirstOrDefault(e => e.Name.Equals("modrinth.index.json", StringComparison.OrdinalIgnoreCase));
        if (mrEntry == null) return false;

        using var stream = mrEntry.Open();
        using var doc = JsonDocument.Parse(stream);
        var (name, mcVer, loader, build) = ParseMetadata(doc.RootElement, initialName);
        result = new FoundInstance(name, mcVer, loader, build, 0, "", "", zipPath);
        return true;
    }

    public static FoundInstance? ReadDir(string dir, string fallbackName)
    {
        try
        {
            var idxPath = Path.Combine(dir, "modrinth.index.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(idxPath));
            var (name, mcVer, loader, build) = ParseMetadata(doc.RootElement, fallbackName);

            var sourceDir = Directory.Exists(Path.Combine(dir, "overrides"))
                ? Path.Combine(dir, "overrides")
                : (Directory.Exists(Path.Combine(dir, "client-overrides")) ? Path.Combine(dir, "client-overrides") : dir);

            return new FoundInstance(name, mcVer, loader, build, 0, "", "", sourceDir, dir);
        }
        catch { return null; }
    }

    private static (string Name, string McVer, string Loader, string Build) ParseMetadata(JsonElement root, string fallbackName)
    {
        var name = root.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? fallbackName : fallbackName;
        var mcVer = "";
        var loader = "Vanilla";
        var build = "";

        if (root.TryGetProperty("dependencies", out var deps))
        {
            if (deps.TryGetProperty("minecraft", out var mcEl)) mcVer = mcEl.GetString() ?? "";
            if (deps.TryGetProperty("fabric-loader", out var fEl)) { loader = "Fabric"; build = fEl.GetString() ?? ""; }
            else if (deps.TryGetProperty("forge", out var foEl)) { loader = "Forge"; build = foEl.GetString() ?? ""; }
            else if (deps.TryGetProperty("neoforge", out var nEl2)) { loader = "NeoForge"; build = nEl2.GetString() ?? ""; }
            else if (deps.TryGetProperty("quilt-loader", out var qEl)) { loader = "Quilt"; build = qEl.GetString() ?? ""; }
        }

        return (name, mcVer, loader, build);
    }
}
