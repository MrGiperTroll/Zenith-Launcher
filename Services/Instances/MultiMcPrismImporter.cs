using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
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
        var mmcEntry = archive.Entries.FirstOrDefault(e => e.Name.Equals("mmc-pack.json", StringComparison.OrdinalIgnoreCase));
        var cfgEntry = archive.Entries.FirstOrDefault(e => e.Name.Equals("instance.cfg", StringComparison.OrdinalIgnoreCase));
        if (mmcEntry == null && cfgEntry == null)
            return false;

        var name = initialName;
        var mcVer = "";
        var loader = "Vanilla";
        var build = "";

        if (cfgEntry != null)
        {
            using var cfgStream = cfgEntry.Open();
            using var sr = new StreamReader(cfgStream);
            foreach (var raw in sr.ReadToEnd().Split('\n'))
            {
                var line = raw.Trim();
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var k = line[..eq].Trim();
                var v = line[(eq + 1)..].Trim();
                if (k.Equals("name", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v))
                    name = v;
                else if ((k.Equals("IntendedVersion", StringComparison.OrdinalIgnoreCase) || k.Equals("MCVersion", StringComparison.OrdinalIgnoreCase)) && string.IsNullOrEmpty(mcVer))
                    mcVer = v;
            }
        }

        if (mmcEntry != null)
        {
            using var stream = mmcEntry.Open();
            using var doc = JsonDocument.Parse(stream);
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
                    using var doc = JsonDocument.Parse(File.ReadAllText(packPath));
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
            if (cfg.TryGetValue("MaxMemAlloc", out var mm) && int.TryParse(mm, out var parsed) && parsed >= 512)
                maxMem = parsed;
            if (cfg.TryGetValue("JavaPath", out var javaPath) && !string.IsNullOrWhiteSpace(javaPath))
                LauncherLog.Warn($"MultiMcPrismImporter: ignored untrusted JavaPath from '{dir}'.");
            cfg.TryGetValue("JvmArgs", out var jvmArgs);

            return new FoundInstance(name, mcVersion.Trim(), loaderType, (loaderBuild ?? "").Trim(),
                maxMem, "", (jvmArgs ?? "").Trim(), gameDir);
        }
        catch { return null; }
    }

    private static void ApplyMmcPackComponents(JsonElement root, ref string mcVer, ref string loader, ref string build)
    {
        if (!root.TryGetProperty("components", out var comps)) return;
        foreach (var c in comps.EnumerateArray())
        {
            var uid = c.GetProperty("uid").GetString() ?? "";
            var ver = c.TryGetProperty("version", out var vEl) ? vEl.GetString() ?? "" : "";
            if (uid == "net.minecraft" && !string.IsNullOrWhiteSpace(ver)) mcVer = ver;
            else if (uid == "net.fabricmc.fabric-loader") { loader = "Fabric"; build = ver; }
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
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return d;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                d[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }
        catch (Exception ex) { LauncherLog.Error("Failed to read instance.cfg", ex); }
        return d;
    }
}
