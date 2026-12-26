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
        var mrEntry = InstanceImportService.FindManifestEntry(archive, "modrinth.index.json");
        if (mrEntry == null) return false;

        using var stream = mrEntry.Open();
        var bytes = InstanceImportService.ReadBoundedStream(stream);
        using var doc = JsonDocument.Parse(bytes);
        var (name, mcVer, loader, build) = ParseMetadata(doc.RootElement, initialName);
        result = new FoundInstance(name, mcVer, loader, build, 0, "", "", zipPath);
        return true;
    }

    public static FoundInstance? ReadDir(string dir, string fallbackName)
    {
        try
        {
            var idxPath = Path.Combine(dir, "modrinth.index.json");
            using var doc = JsonDocument.Parse(InstanceImportService.ReadBoundedText(idxPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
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
        if (root.ValueKind != JsonValueKind.Object)
            return (fallbackName, "", "Vanilla", "");

        var name = root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
            ? nEl.GetString() ?? fallbackName
            : fallbackName;
        var mcVer = "";
        var loader = "Vanilla";
        var build = "";

        if (root.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object)
        {
            if (deps.TryGetProperty("minecraft", out var mcEl) && mcEl.ValueKind == JsonValueKind.String)
                mcVer = mcEl.GetString() ?? "";
            if (deps.TryGetProperty("fabric-loader", out var fEl) && fEl.ValueKind == JsonValueKind.String)
                { loader = "Fabric"; build = fEl.GetString() ?? ""; }
            else if (deps.TryGetProperty("forge", out var foEl) && foEl.ValueKind == JsonValueKind.String)
                { loader = "Forge"; build = foEl.GetString() ?? ""; }
            else if (deps.TryGetProperty("neoforge", out var nEl2) && nEl2.ValueKind == JsonValueKind.String)
                { loader = "NeoForge"; build = nEl2.GetString() ?? ""; }
            else if (deps.TryGetProperty("quilt-loader", out var qEl) && qEl.ValueKind == JsonValueKind.String)
                { loader = "Quilt"; build = qEl.GetString() ?? ""; }
        }

        return (name, mcVer, loader, build);
    }
}
