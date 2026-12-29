using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZenithLauncher.Services.Instances;

/// <summary>
/// Imports vanilla .minecraft roots, version manifests, generic game directories,
/// and inspects zip/mod contents when explicit pack manifests are absent.
/// </summary>
internal static class VanillaAndGenericImporter
{
    private static readonly Regex McVersionRegex = new(@"(?:mc|minecraft)[-_]?((?:1\.\d+|26\.\d+)(?:\.\d+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex GeneralVersionRegex = new(@"[-_+]((?:1\.\d{2}|26\.\d+)(?:\.\d+)?)[-_+.]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static FoundInstance ReadArchiveFallback(ZipArchive archive, string zipPath, string name)
    {
        var (deducedVer, deducedLoader) = DeduceVersionAndLoaderFromArchive(archive);
        return new FoundInstance(name, deducedVer, deducedLoader, "", 0, "", "", zipPath);
    }

    private static (string mcVer, string loader) DeduceVersionAndLoaderFromArchive(ZipArchive archive)
    {
        string bestVer = "";
        string loader = "Vanilla";

        foreach (var entry in archive.Entries)
        {
            var n = entry.FullName.ToLowerInvariant();
            if (n.Contains("fabric") && loader == "Vanilla") loader = "Fabric";
            else if (n.Contains("neoforge")) loader = "NeoForge";
            else if (n.Contains("forge") && loader == "Vanilla") loader = "Forge";
            else if (n.Contains("quilt")) loader = "Quilt";

            if (string.IsNullOrEmpty(bestVer))
            {
                var match = McVersionRegex.Match(entry.Name);
                if (match.Success) bestVer = match.Groups[1].Value;
                else
                {
                    var matchGen = GeneralVersionRegex.Match(entry.Name);
                    if (matchGen.Success) bestVer = matchGen.Groups[1].Value;
                }
            }
        }

        return (bestVer, loader);
    }

    public static List<FoundInstance> ScanVanillaDir(string dir)
    {
        var result = new List<FoundInstance>();
        var versionsDir = Path.Combine(dir, "versions");
        if (Directory.Exists(versionsDir))
        {
            foreach (var vDir in Directory.GetDirectories(versionsDir))
            {
                var vName = Path.GetFileName(vDir);
                var jsonPath = Path.Combine(vDir, vName + ".json");
                if (!File.Exists(jsonPath)) continue;

                var (mcVer, loader, build) = ParseVanillaVersionJson(jsonPath);
                result.Add(new FoundInstance(vName, mcVer, loader, build, 0, "", "", dir));
            }
        }
        else
        {
            var gen = ReadGenericDir(dir, Path.GetFileName(dir));
            if (gen != null) result.Add(gen);
        }
        return result;
    }

    private static (string mcVer, string loader, string build) ParseVanillaVersionJson(string jsonPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(InstanceImportService.ReadBoundedText(jsonPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return ("", "Vanilla", "");
            var id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : "";
            var mainClass = root.TryGetProperty("mainClass", out var mcEl) && mcEl.ValueKind == JsonValueKind.String ? mcEl.GetString() ?? "" : "";
            var inheritsFrom = root.TryGetProperty("inheritsFrom", out var inhEl) && inhEl.ValueKind == JsonValueKind.String ? inhEl.GetString() ?? "" : "";

            var loader = "Vanilla";
            var build = "";
            var mcVer = !string.IsNullOrEmpty(inheritsFrom) ? inheritsFrom : id;

            if (mainClass.Contains("fabric", StringComparison.OrdinalIgnoreCase) || id.Contains("fabric", StringComparison.OrdinalIgnoreCase))
                loader = "Fabric";
            else if (mainClass.Contains("neoforge", StringComparison.OrdinalIgnoreCase) || id.Contains("neoforge", StringComparison.OrdinalIgnoreCase))
                loader = "NeoForge";
            else if (mainClass.Contains("forge", StringComparison.OrdinalIgnoreCase) || id.Contains("forge", StringComparison.OrdinalIgnoreCase))
                loader = "Forge";
            else if (mainClass.Contains("quilt", StringComparison.OrdinalIgnoreCase) || id.Contains("quilt", StringComparison.OrdinalIgnoreCase))
                loader = "Quilt";

            var match = McVersionRegex.Match(id);
            if (match.Success) mcVer = match.Groups[1].Value;

            return (mcVer, loader, build);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException) { LauncherLog.Warn($"Unreadable version metadata: {Path.GetFileName(jsonPath)}"); return ("", "Vanilla", ""); }
    }

    public static FoundInstance? ReadGenericDir(string dir, string fallbackName)
    {
        var gameDir = ResolveGameDirectory(dir);
        var (ver, loader) = InspectGameDirForVersion(gameDir);
        return new FoundInstance(fallbackName, ver, loader, "", 0, "", "", gameDir);
    }

    public static string ResolveGameDirectory(string dir)
    {
        if (Directory.Exists(Path.Combine(dir, ".minecraft"))) return Path.Combine(dir, ".minecraft");
        if (Directory.Exists(Path.Combine(dir, "minecraft"))) return Path.Combine(dir, "minecraft");
        if (Directory.Exists(Path.Combine(dir, "overrides"))) return Path.Combine(dir, "overrides");
        return dir;
    }

    public static (string mcVer, string loader) InspectGameDirForVersion(string gameDir)
    {
        string bestVer = "";
        string loader = "Vanilla";

        // 1. Inspect logs
        var logFile = Path.Combine(gameDir, "logs", "latest.log");
        if (File.Exists(logFile))
        {
            try
            {
                var lines = File.ReadLines(logFile).Take(200);
                foreach (var line in lines)
                {
                    if (line.Contains("Fabric", StringComparison.OrdinalIgnoreCase) && loader == "Vanilla") loader = "Fabric";
                    else if (line.Contains("NeoForge", StringComparison.OrdinalIgnoreCase)) loader = "NeoForge";
                    else if (line.Contains("Forge", StringComparison.OrdinalIgnoreCase) && loader == "Vanilla") loader = "Forge";

                    var m = McVersionRegex.Match(line);
                    if (m.Success)
                    {
                        bestVer = m.Groups[1].Value;
                        break;
                    }
                }
            }
            catch { }
        }

        // 2. Inspect mods directory
        var modsDir = Path.Combine(gameDir, "mods");
        if (Directory.Exists(modsDir))
        {
            var jarFiles = Directory.GetFiles(modsDir, "*.jar");
            foreach (var jar in jarFiles)
            {
                var name = Path.GetFileName(jar).ToLowerInvariant();
                if (name.Contains("fabric") && loader == "Vanilla") loader = "Fabric";
                else if (name.Contains("neoforge")) loader = "NeoForge";
                else if (name.Contains("forge") && loader == "Vanilla") loader = "Forge";
                else if (name.Contains("quilt")) loader = "Quilt";

                if (string.IsNullOrEmpty(bestVer))
                {
                    var m = McVersionRegex.Match(name);
                    if (m.Success) bestVer = m.Groups[1].Value;
                    else
                    {
                        var mGen = GeneralVersionRegex.Match(name);
                        if (mGen.Success) bestVer = mGen.Groups[1].Value;
                    }
                }
            }
        }

        return (bestVer, loader);
    }
}
