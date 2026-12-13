using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace ZenithLauncher.Services;

public sealed record ModDependencyRequirement(
    string ModId,
    string VersionRange,
    string Kind,
    bool IsMandatory);

public sealed class ModDetailedMetadata
{
    public string ModId { get; init; } = string.Empty;
    public string? Name { get; init; }
    public string? Version { get; init; }
    public IReadOnlyList<string> DetectedLoaders { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> MinecraftVersionRanges { get; init; } = Array.Empty<string>();
    public string? LoaderDependencyRange { get; init; }
    public IReadOnlyList<ModDependencyRequirement> Dependencies { get; init; } = Array.Empty<ModDependencyRequirement>();
    public IReadOnlyList<string> Provides { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, string> ProvidedVersions { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public int? DeclaredJavaMajor { get; init; }
    public int? BytecodeJavaMajor { get; init; }
}

/// <summary>
/// Extracts mod identifiers, display metadata, loaders, Minecraft version constraints,
/// dependency requirements, and bytecode target Java versions from mod jar archives.
/// </summary>
public static class ModMetaReader
{
    private readonly record struct ModMetadataCacheKey(string NormalizedPath, long LastWriteTicksUtc, long FileLength);
    private sealed record ModMetadataCacheEntry(bool Found, ModDetailedMetadata? Metadata);

    private const int MaxCacheEntries = 512;
    private static readonly ConcurrentDictionary<ModMetadataCacheKey, ModMetadataCacheEntry> MetadataCache = new();

    public static void ClearCache() => MetadataCache.Clear();

    public static bool TryGetModId(string jarPath, out string modId, out string? version) =>
        TryReadModInfo(jarPath, out modId, out _, out version);

    public static bool TryReadModInfo(string jarPath, out string modId, out string? name, out string? version)
    {
        if (TryReadDetailedMetadata(jarPath, out var detailed))
        {
            modId = detailed.ModId;
            name = detailed.Name;
            version = detailed.Version;
            return modId.Length > 0;
        }

        modId = "";
        name = null;
        version = null;
        return false;
    }

    public static bool TryReadDetailedMetadata(string jarPath, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        if (string.IsNullOrWhiteSpace(jarPath))
            return false;

        ModMetadataCacheKey cacheKey;
        try
        {
            var fullPath = Path.GetFullPath(jarPath);
            var fi = new FileInfo(fullPath);
            if (!fi.Exists)
                return false;

            cacheKey = new ModMetadataCacheKey(fullPath.ToLowerInvariant(), fi.LastWriteTimeUtc.Ticks, fi.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }

        if (MetadataCache.TryGetValue(cacheKey, out var cached))
        {
            if (cached.Found && cached.Metadata != null)
            {
                metadata = cached.Metadata;
                return true;
            }
            return false;
        }

        bool parsed = false;
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            int? bytecodeJava = TryReadJarClassJavaMajor(zip);

            var fabric = FindEntry(zip, "fabric.mod.json");
            if (fabric != null && TryParseFabricModJson(zip, fabric, bytecodeJava, out metadata))
                parsed = true;
            else if (FindEntry(zip, "quilt.mod.json") is { } quilt && TryParseQuiltModJson(zip, quilt, bytecodeJava, out metadata))
                parsed = true;
            else if (FindEntry(zip, "META-INF/neoforge.mods.toml") is { } neoToml && TryParseModsToml(neoToml, forceNeoForge: true, bytecodeJava, out metadata))
                parsed = true;
            else if (FindEntry(zip, "META-INF/mods.toml") is { } forgeToml && TryParseModsToml(forgeToml, forceNeoForge: false, bytecodeJava, out metadata))
                parsed = true;
            else if (FindEntry(zip, "mcmod.info") is { } mcmod && TryParseMcmodInfo(mcmod, bytecodeJava, out metadata))
                parsed = true;
            else if ((FindEntry(zip, "plugin.yml") ?? FindEntry(zip, "paper-plugin.yml")) is { } pluginYml && TryParseBukkitPluginYml(pluginYml, bytecodeJava, out metadata))
                parsed = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
        {
            // Malformed or unreadable zip archive
            parsed = false;
        }

        if (MetadataCache.Count >= MaxCacheEntries)
            MetadataCache.Clear();

        MetadataCache[cacheKey] = new ModMetadataCacheEntry(parsed, parsed ? metadata : null);
        return parsed;
    }

    private static bool TryParseFabricModJson(ZipArchive zip, ZipArchiveEntry entry, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        using var s = entry.Open();
        using var doc = JsonDocument.Parse(s);
        var r = doc.RootElement;
        if (!r.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
            return false;

        var modId = (idEl.GetString() ?? "").Trim().ToLowerInvariant();
        if (modId.Length == 0)
            return false;

        var name = r.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
        var version = r.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() : null;

        var provides = new List<string>();
        var providedVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (r.TryGetProperty("provides", out var provEl) && provEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in provEl.EnumerateArray())
            {
                if (p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString()))
                    provides.Add(p.GetString()!.Trim().ToLowerInvariant());
            }
        }

        var declaredJarPaths = ReadFabricNestedJarPaths(r);
        CollectNestedJarProvides(zip, modId, declaredJarPaths, provides, providedVersions);

        var mcRanges = new List<string>();
        var deps = new List<ModDependencyRequirement>();
        string? loaderRange = null;
        int? declaredJava = null;

        if (r.TryGetProperty("depends", out var depObj) && depObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in depObj.EnumerateObject())
            {
                var key = prop.Name.Trim().ToLowerInvariant();
                var vals = ReadStringOrArray(prop.Value);
                if (key == "minecraft")
                    mcRanges.AddRange(vals);
                else if (key is "fabricloader" or "fabric-loader")
                    loaderRange = string.Join(" ", vals);
                else if (key == "java")
                    declaredJava ??= TryExtractJavaMajorFromRange(vals);
                else
                    deps.Add(new ModDependencyRequirement(key, string.Join(" || ", vals), "depends", IsMandatory: true));
            }
        }

        if (r.TryGetProperty("recommends", out var recObj) && recObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in recObj.EnumerateObject())
            {
                var key = prop.Name.Trim().ToLowerInvariant();
                var vals = ReadStringOrArray(prop.Value);
                deps.Add(new ModDependencyRequirement(key, string.Join(" || ", vals), "recommends", IsMandatory: false));
            }
        }

        ReadFabricConflicts(r, "breaks", deps);
        ReadFabricConflicts(r, "conflicts", deps);

        metadata = new ModDetailedMetadata
        {
            ModId = modId,
            Name = name,
            Version = version,
            DetectedLoaders = new[] { "Fabric" },
            MinecraftVersionRanges = mcRanges,
            LoaderDependencyRange = loaderRange,
            Dependencies = deps,
            Provides = provides,
            ProvidedVersions = providedVersions,
            DeclaredJavaMajor = declaredJava,
            BytecodeJavaMajor = bytecodeJava
        };
        return true;
    }

    private static void ReadFabricConflicts(JsonElement root, string section, List<ModDependencyRequirement> deps)
    {
        if (!root.TryGetProperty(section, out var obj) || obj.ValueKind != JsonValueKind.Object)
            return;

        foreach (var prop in obj.EnumerateObject())
        {
            var key = prop.Name.Trim().ToLowerInvariant();
            var vals = ReadStringOrArray(prop.Value);
            deps.Add(new ModDependencyRequirement(key, string.Join(" || ", vals), "conflicts", IsMandatory: false));
        }
    }

    private static bool TryParseQuiltModJson(ZipArchive zip, ZipArchiveEntry entry, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        using var s = entry.Open();
        using var doc = JsonDocument.Parse(s);
        if (!doc.RootElement.TryGetProperty("quilt_loader", out var ql) || ql.ValueKind != JsonValueKind.Object)
            return false;

        if (!ql.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
            return false;

        var modId = (idEl.GetString() ?? "").Trim().ToLowerInvariant();
        if (modId.Length == 0)
            return false;

        string? name = null;
        if (ql.TryGetProperty("metadata", out var metaEl) && metaEl.ValueKind == JsonValueKind.Object &&
            metaEl.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
        {
            name = nEl.GetString();
        }
        var version = ql.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() : null;

        var provides = new List<string>();
        var providedVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ql.TryGetProperty("provides", out var provArr) && provArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in provArr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                {
                    provides.Add(item.GetString()!.Trim().ToLowerInvariant());
                }
                else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var pidEl) && pidEl.ValueKind == JsonValueKind.String)
                {
                    var pid = pidEl.GetString()?.Trim().ToLowerInvariant();
                    if (!string.IsNullOrEmpty(pid))
                    {
                        provides.Add(pid);
                        if (item.TryGetProperty("version", out var pVerEl) && pVerEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(pVerEl.GetString()))
                            providedVersions.TryAdd(pid, pVerEl.GetString()!.Trim());
                    }
                }
            }
        }

        var declaredJarPaths = ReadQuiltNestedJarPaths(ql);
        CollectNestedJarProvides(zip, modId, declaredJarPaths, provides, providedVersions);

        var mcRanges = new List<string>();
        var deps = new List<ModDependencyRequirement>();
        string? loaderRange = null;

        if (ql.TryGetProperty("depends", out var depArr) && depArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in depArr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                {
                    deps.Add(new ModDependencyRequirement(item.GetString()!.Trim().ToLowerInvariant(), "*", "depends", true));
                }
                else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var didEl))
                {
                    var depId = (didEl.GetString() ?? "").Trim().ToLowerInvariant();
                    var versions = item.TryGetProperty("versions", out var dvEl) ? ReadStringOrArray(dvEl) : new List<string> { "*" };
                    bool optional = item.TryGetProperty("optional", out var optEl) && optEl.ValueKind == JsonValueKind.True;
                    if (depId == "minecraft")
                        mcRanges.AddRange(versions);
                    else if (depId == "quilt_loader")
                        loaderRange = string.Join(" ", versions);
                    else if (!string.IsNullOrEmpty(depId))
                        deps.Add(new ModDependencyRequirement(depId, string.Join(" || ", versions), optional ? "recommends" : "depends", !optional));
                }
            }
        }

        metadata = new ModDetailedMetadata
        {
            ModId = modId,
            Name = name,
            Version = version,
            DetectedLoaders = new[] { "Quilt" },
            MinecraftVersionRanges = mcRanges,
            LoaderDependencyRange = loaderRange,
            Dependencies = deps,
            Provides = provides,
            ProvidedVersions = providedVersions,
            BytecodeJavaMajor = bytecodeJava
        };
        return true;
    }

    private static bool TryParseModsToml(ZipArchiveEntry entry, bool forceNeoForge, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        using var reader = new StreamReader(entry.Open());
        var text = reader.ReadToEnd();

        string? modId = null, disp = null, ver = null, loaderVersion = null, modLoaderHeader = null;
        var deps = new List<ModDependencyRequirement>();
        var mcRanges = new List<string>();
        string? loaderRange = null;
        bool hasNeoForgeDep = forceNeoForge;
        bool hasForgeDep = false;

        string currentSection = string.Empty;
        int modsBlockIndex = 0;
        string? curDepModId = null, curDepType = null, curDepRange = null;
        bool? curDepMandatory = null;

        void FlushCurrentDependency()
        {
            if (string.IsNullOrWhiteSpace(curDepModId))
                return;

            var cleanId = curDepModId.Trim().ToLowerInvariant();
            var range = string.IsNullOrWhiteSpace(curDepRange) ? "*" : curDepRange.Trim();
            bool mandatory = curDepMandatory ??
                (!string.Equals(curDepType, "optional", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(curDepType, "incompatible", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(curDepType, "discouraged", StringComparison.OrdinalIgnoreCase));

            if (cleanId == "minecraft")
            {
                if (mandatory && range != "*")
                    mcRanges.Add(range);
            }
            else if (cleanId == "neoforge")
            {
                hasNeoForgeDep = true;
                loaderRange = range;
            }
            else if (cleanId == "forge")
            {
                hasForgeDep = true;
                loaderRange = range;
            }
            else
            {
                var kind = string.Equals(curDepType, "incompatible", StringComparison.OrdinalIgnoreCase)
                    ? "conflicts"
                    : (mandatory ? "depends" : "recommends");
                deps.Add(new ModDependencyRequirement(cleanId, range, kind, mandatory));
            }

            curDepModId = curDepType = curDepRange = null;
            curDepMandatory = null;
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = StripTomlComment(raw).Trim();
            if (line.Length == 0)
                continue;

            if (line.StartsWith("[[", StringComparison.Ordinal) || line.StartsWith("[", StringComparison.Ordinal))
            {
                if (currentSection.StartsWith("dependencies", StringComparison.OrdinalIgnoreCase))
                    FlushCurrentDependency();

                currentSection = line.Trim('[', ']', ' ');
                if (currentSection.Equals("mods", StringComparison.OrdinalIgnoreCase))
                    modsBlockIndex++;
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            var key = line[..eq].Trim().Trim('"', '\'');
            var val = line[(eq + 1)..].Trim().Trim('"', '\'');

            if (currentSection.Length == 0)
            {
                if (key.Equals("modLoader", StringComparison.OrdinalIgnoreCase)) modLoaderHeader = val;
                else if (key.Equals("loaderVersion", StringComparison.OrdinalIgnoreCase)) loaderVersion = val;
            }
            else if (currentSection.Equals("mods", StringComparison.OrdinalIgnoreCase))
            {
                if (modsBlockIndex <= 1)
                {
                    if (key.Equals("modId", StringComparison.OrdinalIgnoreCase)) modId ??= val;
                    else if (key.Equals("displayName", StringComparison.OrdinalIgnoreCase)) disp ??= val;
                    else if (key.Equals("version", StringComparison.OrdinalIgnoreCase)) ver ??= val;
                }
            }
            else if (currentSection.StartsWith("dependencies", StringComparison.OrdinalIgnoreCase))
            {
                if (key.Equals("modId", StringComparison.OrdinalIgnoreCase)) curDepModId = val;
                else if (key.Equals("versionRange", StringComparison.OrdinalIgnoreCase)) curDepRange = val;
                else if (key.Equals("type", StringComparison.OrdinalIgnoreCase)) curDepType = val;
                else if (key.Equals("mandatory", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(val, out var b))
                        curDepMandatory = b;
                }
            }
        }

        if (currentSection.StartsWith("dependencies", StringComparison.OrdinalIgnoreCase))
            FlushCurrentDependency();

        if (string.IsNullOrWhiteSpace(modId))
            return false;

        var loaders = new List<string>();
        if (hasNeoForgeDep || (modLoaderHeader?.Contains("neoforge", StringComparison.OrdinalIgnoreCase) ?? false))
            loaders.Add("NeoForge");
        if (hasForgeDep || loaders.Count == 0)
            loaders.Add("Forge");

        metadata = new ModDetailedMetadata
        {
            ModId = modId.Trim().ToLowerInvariant(),
            Name = disp,
            Version = ver,
            DetectedLoaders = loaders.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            MinecraftVersionRanges = mcRanges,
            LoaderDependencyRange = loaderRange ?? loaderVersion,
            Dependencies = deps,
            BytecodeJavaMajor = bytecodeJava
        };
        return true;
    }

    private static bool TryParseMcmodInfo(ZipArchiveEntry entry, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        using var s = entry.Open();
        using var doc = JsonDocument.Parse(s);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return false;

        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!e.TryGetProperty("modid", out var idEl) || idEl.ValueKind != JsonValueKind.String)
                continue;

            var modId = (idEl.GetString() ?? "").Trim().ToLowerInvariant();
            if (modId.Length == 0)
                continue;

            var name = e.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
            var version = e.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() : null;
            var mcVersion = e.TryGetProperty("mcversion", out var mcEl) && mcEl.ValueKind == JsonValueKind.String ? mcEl.GetString() : null;

            metadata = new ModDetailedMetadata
            {
                ModId = modId,
                Name = name,
                Version = version,
                DetectedLoaders = new[] { "Forge" },
                MinecraftVersionRanges = string.IsNullOrWhiteSpace(mcVersion) ? Array.Empty<string>() : new[] { mcVersion.Trim() },
                BytecodeJavaMajor = bytecodeJava
            };
            return true;
        }

        return false;
    }

    private static bool TryParseBukkitPluginYml(ZipArchiveEntry entry, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        using var s = new StreamReader(entry.Open());
        string modId = "", version = "";
        string? name = null;
        string? line;
        while ((line = s.ReadLine()) != null)
        {
            var t = line.Trim();
            if (t.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
            {
                var rawName = t[5..].Trim(' ', '"', '\'');
                modId = rawName.ToLowerInvariant();
                name = rawName;
            }
            else if (t.StartsWith("version:", StringComparison.OrdinalIgnoreCase))
            {
                version = t[8..].Trim(' ', '"', '\'');
            }
        }

        if (modId.Length == 0)
            return false;

        metadata = new ModDetailedMetadata
        {
            ModId = modId,
            Name = name,
            Version = version,
            DetectedLoaders = new[] { "Bukkit" },
            BytecodeJavaMajor = bytecodeJava
        };
        return true;
    }

    private static List<string> ReadStringOrArray(JsonElement el)
    {
        var list = new List<string>();
        if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
            list.Add(el.GetString()!.Trim());
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    list.Add(item.GetString()!.Trim());
            }
        }
        return list;
    }

    private static int? TryExtractJavaMajorFromRange(IReadOnlyList<string> vals)
    {
        foreach (var v in vals)
        {
            var m = System.Text.RegularExpressions.Regex.Match(v, @"(\d+)");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var major) && major is >= 8 and <= 30)
                return major;
        }
        return null;
    }

    private static string StripTomlComment(string raw)
    {
        bool inQuotes = false;
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '"' && (i == 0 || raw[i - 1] != '\\'))
                inQuotes = !inQuotes;
            else if (raw[i] == '#' && !inQuotes)
                return raw[..i];
        }
        return raw;
    }

    private static int? TryReadJarClassJavaMajor(ZipArchive zip)
    {
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".class", StringComparison.OrdinalIgnoreCase));
        if (entry == null)
            return null;

        try
        {
            using var stream = entry.Open();
            Span<byte> header = stackalloc byte[8];
            if (stream.Read(header) == 8 &&
                header[0] == 0xCA && header[1] == 0xFE && header[2] == 0xBA && header[3] == 0xBE)
            {
                int classMajor = (header[6] << 8) | header[7];
                if (classMajor >= 45)
                    return classMajor - 44;
            }
        }
        catch { /* ignore unreadable class entry */ }

        return null;
    }

    private static List<string> ReadFabricNestedJarPaths(JsonElement root)
    {
        var paths = new List<string>();
        if (!root.TryGetProperty("jars", out var jarsEl) || jarsEl.ValueKind != JsonValueKind.Array)
            return paths;

        foreach (var item in jarsEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("file", out var fileEl) &&
                fileEl.ValueKind == JsonValueKind.String)
            {
                var f = fileEl.GetString()?.Trim().TrimStart('/');
                if (!string.IsNullOrEmpty(f))
                    paths.Add(f);
            }
        }
        return paths;
    }

    private static List<string> ReadQuiltNestedJarPaths(JsonElement quiltLoader)
    {
        var paths = new List<string>();
        if (!quiltLoader.TryGetProperty("jars", out var jarsEl) || jarsEl.ValueKind != JsonValueKind.Array)
            return paths;

        foreach (var item in jarsEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var f = item.GetString()?.Trim().TrimStart('/');
                if (!string.IsNullOrEmpty(f))
                    paths.Add(f);
            }
        }
        return paths;
    }

    private static void CollectNestedJarProvides(
        ZipArchive zip,
        string parentModId,
        IReadOnlyList<string> declaredJarPaths,
        List<string> provides,
        Dictionary<string, string> providedVersions)
    {
        const int maxNestedJars = 256;
        const long maxNestedJarBytes = 16L * 1024 * 1024;

        var seenProvides = new HashSet<string>(provides, StringComparer.OrdinalIgnoreCase);
        var nestedEntries = new List<ZipArchiveEntry>();
        var seenEntryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rel in declaredJarPaths)
        {
            var normalized = rel.Replace('\\', '/');
            var found = FindEntry(zip, normalized);
            if (found != null && seenEntryPaths.Add(found.FullName))
                nestedEntries.Add(found);
        }

        foreach (var entry in zip.Entries)
        {
            if (nestedEntries.Count >= maxNestedJars)
                break;
            if (entry.FullName.StartsWith("META-INF/jars/", StringComparison.OrdinalIgnoreCase) &&
                entry.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                seenEntryPaths.Add(entry.FullName))
            {
                nestedEntries.Add(entry);
            }
        }

        foreach (var jarEntry in nestedEntries.Take(maxNestedJars))
        {
            if (jarEntry.Length <= 0 || jarEntry.Length > maxNestedJarBytes)
                continue;

            byte[]? rented = null;
            try
            {
                int expectedLen = (int)jarEntry.Length;
                rented = ArrayPool<byte>.Shared.Rent(expectedLen);
                int totalRead = 0;

                using (var rawStream = jarEntry.Open())
                {
                    while (true)
                    {
                        if (totalRead == rented.Length)
                        {
                            if (totalRead >= maxNestedJarBytes)
                            {
                                totalRead = -1;
                                break;
                            }
                            int nextSize = (int)Math.Min(maxNestedJarBytes, (long)rented.Length * 2);
                            var bigger = ArrayPool<byte>.Shared.Rent(nextSize);
                            Buffer.BlockCopy(rented, 0, bigger, 0, totalRead);
                            ArrayPool<byte>.Shared.Return(rented);
                            rented = bigger;
                        }

                        int read = rawStream.Read(rented, totalRead, rented.Length - totalRead);
                        if (read <= 0)
                            break;
                        totalRead += read;
                    }
                }

                if (totalRead <= 0)
                    continue;

                using var ms = new MemoryStream(rented, 0, totalRead, writable: false);
                using var nestedZip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
                ExtractNestedModIds(nestedZip, parentModId, provides, seenProvides, providedVersions);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException)
            {
                // Skip unreadable or non-mod nested jar entry safely.
            }
            finally
            {
                if (rented != null)
                    ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static void ExtractNestedModIds(
        ZipArchive nestedZip,
        string parentModId,
        List<string> provides,
        HashSet<string> seenProvides,
        Dictionary<string, string> providedVersions)
    {
        void AddProvided(string? id, string? version)
        {
            if (string.IsNullOrWhiteSpace(id))
                return;
            var clean = id.Trim().ToLowerInvariant();
            if (clean.Length == 0 || string.Equals(clean, parentModId, StringComparison.OrdinalIgnoreCase))
                return;
            if (seenProvides.Add(clean))
                provides.Add(clean);
            if (!string.IsNullOrWhiteSpace(version))
                providedVersions.TryAdd(clean, version.Trim());
        }

        var fabric = FindEntry(nestedZip, "fabric.mod.json");
        if (fabric != null)
        {
            using var s = fabric.Open();
            using var doc = JsonDocument.Parse(s);
            var r = doc.RootElement;
            var nestedId = r.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
            var nestedVer = r.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() : null;
            AddProvided(nestedId, nestedVer);
            if (r.TryGetProperty("provides", out var pEl) && pEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pEl.EnumerateArray())
                {
                    if (p.ValueKind == JsonValueKind.String)
                        AddProvided(p.GetString(), nestedVer);
                }
            }
            return;
        }

        var quilt = FindEntry(nestedZip, "quilt.mod.json");
        if (quilt != null)
        {
            using var s = quilt.Open();
            using var doc = JsonDocument.Parse(s);
            if (!doc.RootElement.TryGetProperty("quilt_loader", out var ql) || ql.ValueKind != JsonValueKind.Object)
                return;
            var nestedId = ql.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
            var nestedVer = ql.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() : null;
            AddProvided(nestedId, nestedVer);
            if (ql.TryGetProperty("provides", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pArr.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                        AddProvided(item.GetString(), nestedVer);
                    else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var pidEl) && pidEl.ValueKind == JsonValueKind.String)
                    {
                        var pVer = item.TryGetProperty("version", out var pvEl) && pvEl.ValueKind == JsonValueKind.String ? pvEl.GetString() : nestedVer;
                        AddProvided(pidEl.GetString(), pVer);
                    }
                }
            }
        }
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive zip, string name) =>
        zip.Entries.FirstOrDefault(e => e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
}
