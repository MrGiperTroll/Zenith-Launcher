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
        var cfEntry = InstanceImportService.FindManifestEntry(archive, "manifest.json");
        if (cfEntry == null) return false;

        using var stream = cfEntry.Open();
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
            var manifestPath = Path.Combine(dir, "manifest.json");
            using var doc = JsonDocument.Parse(InstanceImportService.ReadBoundedText(manifestPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var (name, mcVer, loader, build) = ParseMetadata(root, fallbackName);

            var ovName = root.TryGetProperty("overrides", out var ovEl) &&
                         ovEl.ValueKind == JsonValueKind.String &&
                         !string.IsNullOrWhiteSpace(ovEl.GetString())
                ? ovEl.GetString()!.Trim()
                : "overrides";
            string sourceDir;
            if (ovName is "." or "./" or ".\\")
            {
                sourceDir = dir;
            }
            else
            {
                var overridesDir = RequiredPackFiles.Under(dir, ovName);
                sourceDir = Directory.Exists(overridesDir) ? overridesDir : dir;
            }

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

        if (root.TryGetProperty("minecraft", out var mcObj) && mcObj.ValueKind == JsonValueKind.Object)
        {
            if (mcObj.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String)
                mcVer = vEl.GetString() ?? "";
            if (mcObj.TryGetProperty("modLoaders", out var mlArr) && mlArr.ValueKind == JsonValueKind.Array && mlArr.GetArrayLength() > 0)
            {
                JsonElement? selected = null;
                foreach (var item in mlArr.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (item.TryGetProperty("primary", out var primaryEl) && primaryEl.ValueKind == JsonValueKind.True)
                    {
                        selected = item;
                        break;
                    }
                    selected ??= item;
                }

                if (selected is { } loaderObj &&
                    loaderObj.TryGetProperty("id", out var idEl) &&
                    idEl.ValueKind == JsonValueKind.String &&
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
