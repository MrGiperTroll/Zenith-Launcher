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

    internal static (string Name, string McVer, string Loader, string Build) ParseMetadata(JsonElement root, string fallbackName)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("dependencies", out var deps) || deps.ValueKind != JsonValueKind.Object ||
            !deps.TryGetProperty("minecraft", out var minecraft) || minecraft.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(minecraft.GetString()))
            throw new InvalidDataException("Modrinth manifest is missing the Minecraft version.");

        var name = root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
            ? nEl.GetString() : null;
        var loader = "Vanilla";
        var build = "";
        foreach (var (key, type) in new[] { ("fabric-loader", "Fabric"), ("forge", "Forge"),
                     ("neoforge", "NeoForge"), ("quilt-loader", "Quilt") })
        {
            if (!deps.TryGetProperty(key, out var value)) continue;
            if (loader != "Vanilla" || value.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(value.GetString()))
                throw new InvalidDataException("Modrinth manifest has invalid or conflicting mod loaders.");
            loader = type;
            build = value.GetString()!;
        }

        return (string.IsNullOrWhiteSpace(name) ? fallbackName : name, minecraft.GetString()!, loader, build);
    }
}
