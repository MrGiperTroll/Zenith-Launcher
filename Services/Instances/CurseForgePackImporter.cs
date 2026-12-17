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
/// Imports CurseForge modpacks (.zip archives and extracted manifest.json folders).
/// </summary>
internal static class CurseForgePackImporter
{
    public static bool TryReadArchive(ZipArchive archive, string zipPath, string initialName, out FoundInstance? result)
    {
        result = null;
        var cfEntry = archive.Entries.FirstOrDefault(e => e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
        if (cfEntry == null) return false;

        using var stream = cfEntry.Open();
        using var doc = JsonDocument.Parse(stream);
        var (name, mcVer, loader, build) = ParseMetadata(doc.RootElement, initialName);
        result = new FoundInstance(name, mcVer, loader, build, 0, "", "", zipPath);
        return true;
    }

    public static FoundInstance? ReadDir(string dir, string fallbackName)
    {
        try
        {
            var manifestPath = Path.Combine(dir, "manifest.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = doc.RootElement;
            var (name, mcVer, loader, build) = ParseMetadata(root, fallbackName);

            var ovName = root.TryGetProperty("overrides", out var ovEl) && !string.IsNullOrWhiteSpace(ovEl.GetString())
                ? ovEl.GetString()!
                : "overrides";
            var overridesDir = RequiredPackFiles.Under(dir, ovName);
            var sourceDir = Directory.Exists(overridesDir) ? overridesDir : dir;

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

        if (root.TryGetProperty("minecraft", out var mcObj))
        {
            if (mcObj.TryGetProperty("version", out var vEl)) mcVer = vEl.GetString() ?? "";
            if (mcObj.TryGetProperty("modLoaders", out var mlArr) && mlArr.ValueKind == JsonValueKind.Array && mlArr.GetArrayLength() > 0)
            {
                JsonElement? selected = null;
                foreach (var item in mlArr.EnumerateArray())
                {
                    if (item.TryGetProperty("primary", out var primaryEl) && primaryEl.ValueKind == JsonValueKind.True)
                    {
                        selected = item;
                        break;
                    }
                    selected ??= item;
                }

                if (selected is { } loaderObj &&
                    loaderObj.TryGetProperty("id", out var idEl) &&
                    idEl.GetString() is { } lid)
                {
                    if (lid.StartsWith("fabric-", StringComparison.OrdinalIgnoreCase)) { loader = "Fabric"; build = lid[7..]; }
                    else if (lid.StartsWith("forge-", StringComparison.OrdinalIgnoreCase)) { loader = "Forge"; build = lid[6..]; }
                    else if (lid.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase)) { loader = "NeoForge"; build = lid[9..]; }
                    else if (lid.StartsWith("quilt-", StringComparison.OrdinalIgnoreCase)) { loader = "Quilt"; build = lid[6..]; }
                }
            }
        }

        return (name, mcVer, loader, build);
    }
}
