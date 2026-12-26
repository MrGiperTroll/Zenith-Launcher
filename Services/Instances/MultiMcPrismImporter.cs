using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace ZenithLauncher.Services.Instances;

/// <summary>
/// Imports MultiMC and Prism Launcher instance directories and zip exports
/// (instance.cfg + mmc-pack.json).
/// </summary>
internal static class MultiMcPrismImporter
{
    public static bool TryReadArchive(ZipArchive archive, string zipPath, string initialName, out FoundInstance? result)
    {
        result = null;
        var mmcEntry = InstanceImportService.FindManifestEntry(archive, "mmc-pack.json");
        var cfgEntry = InstanceImportService.FindManifestEntry(archive, "instance.cfg");
        if (mmcEntry == null && cfgEntry == null)
            return false;

        var name = initialName;
        var mcVer = "";
        var loader = "Vanilla";
        var build = "";

        if (cfgEntry != null)
        {
            using var cfgStream = cfgEntry.Open();
            var cfgBytes = InstanceImportService.ReadBoundedStream(cfgStream);
            var cfgText = Encoding.UTF8.GetString(cfgBytes);
            var cfg = ParseIniText(cfgText);
            if (cfg.TryGetValue("name", out var n) && !string.IsNullOrWhiteSpace(n))
                name = n;
            if (cfg.TryGetValue("IntendedVersion", out var iv) && !string.IsNullOrWhiteSpace(iv))
                mcVer = iv;
            else if (cfg.TryGetValue("MCVersion", out var mv) && !string.IsNullOrWhiteSpace(mv))
                mcVer = mv;
        }

        if (mmcEntry != null)
        {
            using var stream = mmcEntry.Open();
            var bytes = InstanceImportService.ReadBoundedStream(stream);
            using var doc = JsonDocument.Parse(bytes);
            ApplyMmcPackComponents(doc.RootElement, ref mcVer, ref loader, ref build);
        }

        result = new FoundInstance(name, mcVer, loader, build, 0, "", "", zipPath);
        return true;
    }

    public static FoundInstance? ReadInstanceDir(string dir, string fallbackName)
    {
        try
        {
            var cfg = ReadIni(Path.Combine(dir, "instance.cfg"));
            var name = cfg.TryGetValue("name", out var n) && !string.IsNullOrWhiteSpace(n) ? n.Trim() : fallbackName;
            var mcVersion = cfg.GetValueOrDefault("IntendedVersion") ?? cfg.GetValueOrDefault("MCVersion") ?? "";
            var loaderType = "Vanilla";
            var loaderBuild = "";

            var packPath = Path.Combine(dir, "mmc-pack.json");
            if (File.Exists(packPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(InstanceImportService.ReadBoundedText(packPath));
                    ApplyMmcPackComponents(doc.RootElement, ref mcVersion, ref loaderType, ref loaderBuild);
                }
                catch (Exception ex) { LauncherLog.Error("Failed to read mmc-pack.json", ex); }
            }

            var gameDir = VanillaAndGenericImporter.ResolveGameDirectory(dir);
            if (string.IsNullOrEmpty(mcVersion))
            {
                var (v, l) = VanillaAndGenericImporter.InspectGameDirForVersion(gameDir);
                mcVersion = v;
                if (loaderType == "Vanilla") loaderType = l;
            }

            int maxMem = 0;
            bool allowMemory = !cfg.TryGetValue("OverrideMemory", out var om) || !IsExplicitFalse(om);
            if (allowMemory && cfg.TryGetValue("MaxMemAlloc", out var mm) && int.TryParse(mm, out var parsed) && parsed >= 512)
                maxMem = parsed;
            if (cfg.TryGetValue("JavaPath", out var javaPath) && !string.IsNullOrWhiteSpace(javaPath))
                LauncherLog.Warn($"MultiMcPrismImporter: ignored untrusted JavaPath from '{dir}'.");
            string? jvmArgs = null;
            bool allowJvmArgs = !cfg.TryGetValue("OverrideJavaArgs", out var oj) || !IsExplicitFalse(oj);
            if (allowJvmArgs)
                cfg.TryGetValue("JvmArgs", out jvmArgs);

            return new FoundInstance(name, mcVersion.Trim(), loaderType, (loaderBuild ?? "").Trim(),
                maxMem, "", (jvmArgs ?? "").Trim(), gameDir);
        }
        catch { return null; }
    }

    private static bool IsExplicitFalse(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("0", StringComparison.Ordinal);
    }

    private static void ApplyMmcPackComponents(JsonElement root, ref string mcVer, ref string loader, ref string build)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("components", out var comps) ||
            comps.ValueKind != JsonValueKind.Array)
            return;

        // Pass 1: resolve net.minecraft first so StripMcPrefix always knows mcVer regardless of array order.
        foreach (var c in comps.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            var uid = c.TryGetProperty("uid", out var uidEl) && uidEl.ValueKind == JsonValueKind.String ? uidEl.GetString() ?? "" : "";
            var ver = c.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() ?? "" : "";
            if (uid == "net.minecraft" && !string.IsNullOrWhiteSpace(ver))
                mcVer = ver;
        }

        // Pass 2: resolve loader component.
        foreach (var c in comps.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            var uid = c.TryGetProperty("uid", out var uidEl) && uidEl.ValueKind == JsonValueKind.String ? uidEl.GetString() ?? "" : "";
            var ver = c.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() ?? "" : "";
            if (uid == "net.fabricmc.fabric-loader") { loader = "Fabric"; build = ver; }
            else if (uid == "net.minecraftforge") { loader = "Forge"; build = StripMcPrefix(mcVer, ver); }
            else if (uid == "net.neoforged") { loader = "NeoForge"; build = StripMcPrefix(mcVer, ver); }
            else if (uid == "org.quiltmc.quilt-loader") { loader = "Quilt"; build = ver; }
        }
    }

    private static string StripMcPrefix(string mcVersion, string loaderVersion)
    {
        if (!string.IsNullOrWhiteSpace(mcVersion) &&
            loaderVersion.StartsWith(mcVersion + "-", StringComparison.OrdinalIgnoreCase))
            return loaderVersion[(mcVersion.Length + 1)..];
        return loaderVersion;
    }

    private static Dictionary<string, string> ReadIni(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return ParseIniText(InstanceImportService.ReadBoundedText(path));
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to read instance.cfg", ex);
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static Dictionary<string, string> ParseIniText(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var currentSection = string.Empty;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.StartsWith('[') && line.EndsWith(']') && line.Length > 2)
            {
                currentSection = line[1..^1].Trim();
                continue;
            }
            if (currentSection.Length != 0 && !currentSection.Equals("General", StringComparison.OrdinalIgnoreCase))
                continue;

            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            d[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return d;
    }
}
