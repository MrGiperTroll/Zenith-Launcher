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
    bool IsMandatory,
    string? TargetLoader = null);

public sealed record ModMinecraftRange(
    string Range,
    bool IsMaven,
    bool IsExact = false,
    string? TargetLoader = null);

public sealed class ModDetailedMetadata
{
    public string ModId { get; init; } = string.Empty;
    public string? Name { get; init; }
    public string? Version { get; init; }
    public IReadOnlyList<string> DetectedLoaders { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> MinecraftVersionRanges { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ModMinecraftRange> TypedMinecraftVersionRanges { get; init; } = Array.Empty<ModMinecraftRange>();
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

            var multiCandidates = new List<ModDetailedMetadata>(2);
            if (FindEntry(zip, "fabric.mod.json") is { } fabric && TryParseFabricModJson(zip, fabric, bytecodeJava, out var fabricMeta))
                multiCandidates.Add(fabricMeta);
            if (FindEntry(zip, "quilt.mod.json") is { } quilt && TryParseQuiltModJson(zip, quilt, bytecodeJava, out var quiltMeta))
                multiCandidates.Add(quiltMeta);
            if (FindEntry(zip, "META-INF/neoforge.mods.toml") is { } neoToml && TryParseModsToml(zip, neoToml, forceNeoForge: true, bytecodeJava, out var neoMeta))
                multiCandidates.Add(neoMeta);
            if (FindEntry(zip, "META-INF/mods.toml") is { } forgeToml && TryParseModsToml(zip, forgeToml, forceNeoForge: false, bytecodeJava, out var forgeMeta))
                multiCandidates.Add(forgeMeta);

            if (multiCandidates.Count == 1)
            {
                metadata = multiCandidates[0];
                parsed = true;
            }
            else if (multiCandidates.Count > 1)
            {
                metadata = MergeMultiLoaderMetadata(multiCandidates);
                parsed = true;
            }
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

    private const int MaxMetadataEntryBytes = 2 * 1024 * 1024;

    private static byte[] ReadEntryBounded(ZipArchiveEntry entry, int maxBytes = MaxMetadataEntryBytes)
    {
        using var s = entry.Open();
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int read;
        while ((read = s.Read(buf, 0, buf.Length)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new InvalidDataException($"ZIP metadata entry '{entry.FullName}' exceeds {maxBytes} bytes.");
            ms.Write(buf, 0, read);
        }
        var bytes = ms.ToArray();
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return bytes[3..];
        return bytes;
    }

    private static string ReadEntryTextBounded(ZipArchiveEntry entry, int maxBytes = MaxMetadataEntryBytes) =>
        System.Text.Encoding.UTF8.GetString(ReadEntryBounded(entry, maxBytes));

    private static bool TryParseFabricModJson(ZipArchive zip, ZipArchiveEntry entry, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        using var doc = JsonDocument.Parse(ReadEntryBounded(entry));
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
                    deps.Add(new ModDependencyRequirement(key, string.Join(" || ", vals), "depends", IsMandatory: true, TargetLoader: "Fabric"));
            }
        }

        if (r.TryGetProperty("recommends", out var recObj) && recObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in recObj.EnumerateObject())
            {
                var key = prop.Name.Trim().ToLowerInvariant();
                var vals = ReadStringOrArray(prop.Value);
                deps.Add(new ModDependencyRequirement(key, string.Join(" || ", vals), "recommends", IsMandatory: false, TargetLoader: "Fabric"));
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
            TypedMinecraftVersionRanges = mcRanges.Select(r => new ModMinecraftRange(r, IsMaven: false, TargetLoader: "Fabric")).ToList(),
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
            deps.Add(new ModDependencyRequirement(key, string.Join(" || ", vals), "conflicts", IsMandatory: false, TargetLoader: "Fabric"));
        }
    }

    private static bool TryParseQuiltModJson(ZipArchive zip, ZipArchiveEntry entry, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        using var doc = JsonDocument.Parse(ReadEntryBounded(entry));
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
                    deps.Add(new ModDependencyRequirement(item.GetString()!.Trim().ToLowerInvariant(), "*", "depends", true, TargetLoader: "Quilt"));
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
                        deps.Add(new ModDependencyRequirement(depId, string.Join(" || ", versions), optional ? "recommends" : "depends", !optional, TargetLoader: "Quilt"));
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
            TypedMinecraftVersionRanges = mcRanges.Select(r => new ModMinecraftRange(r, IsMaven: false, TargetLoader: "Quilt")).ToList(),
            LoaderDependencyRange = loaderRange,
            Dependencies = deps,
            Provides = provides,
            ProvidedVersions = providedVersions,
            BytecodeJavaMajor = bytecodeJava
        };
        return true;
    }

    private static bool TryParseModsToml(ZipArchive zip, ZipArchiveEntry entry, bool forceNeoForge, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        var text = ReadEntryTextBounded(entry);

        string? modId = null, disp = null, ver = null, loaderVersion = null, modLoaderHeader = null;
        var extraModBlocks = new List<(string Id, string? Version)>();
        string? curExtraId = null, curExtraVer = null;
        var rawDeps = new List<(string? OwnerModId, string ModId, string Range, string Kind, bool Mandatory)>();
        var rawMcRanges = new List<(string? OwnerModId, string Range)>();
        string? loaderRange = null;
        bool hasNeoForgeDep = forceNeoForge;
        bool hasForgeDep = false;

        string currentSection = string.Empty;
        string? currentDepOwner = null;
        int modsBlockIndex = 0;
        bool inInlineModsArray = false;
        string? curDepModId = null, curDepType = null, curDepRange = null;
        bool? curDepMandatory = null;

        void RegisterInlineModEntry(string inlineLine)
        {
            var inlineId = ExtractInlineTomlField(inlineLine, "modId");
            if (string.IsNullOrWhiteSpace(inlineId))
                return;
            var inlineVer = ExtractInlineTomlField(inlineLine, "version");
            var inlineDisp = ExtractInlineTomlField(inlineLine, "displayName");
            if (string.IsNullOrWhiteSpace(modId))
            {
                modId = inlineId;
                disp ??= inlineDisp;
                ver ??= inlineVer;
            }
            else
            {
                extraModBlocks.Add((inlineId.Trim().ToLowerInvariant(), ResolveTomlVersion(zip, inlineVer)));
            }
        }

        void FlushExtraModBlock()
        {
            if (modsBlockIndex > 1 && !string.IsNullOrWhiteSpace(curExtraId))
                extraModBlocks.Add((curExtraId.Trim().ToLowerInvariant(), ResolveTomlVersion(zip, curExtraVer)));
            curExtraId = curExtraVer = null;
        }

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
                    rawMcRanges.Add((currentDepOwner, range));
            }
            else if (cleanId == "neoforge")
            {
                if (mandatory)
                {
                    hasNeoForgeDep = true;
                    loaderRange = range;
                }
            }
            else if (cleanId == "forge")
            {
                if (mandatory)
                {
                    hasForgeDep = true;
                    loaderRange = range;
                }
            }
            else
            {
                var kind = string.Equals(curDepType, "incompatible", StringComparison.OrdinalIgnoreCase)
                    ? "conflicts"
                    : (mandatory ? "depends" : "recommends");
                rawDeps.Add((currentDepOwner, cleanId, range, kind, mandatory));
            }

            curDepModId = curDepType = curDepRange = null;
            curDepMandatory = null;
        }

        string? multilineDelim = null;
        foreach (var raw in text.Split('\n'))
        {
            if (multilineDelim != null)
            {
                var closeIdx = raw.IndexOf(multilineDelim, StringComparison.Ordinal);
                if (closeIdx >= 0)
                    multilineDelim = null;
                continue;
            }

            var line = StripTomlCommentAndDetectMultiline(raw, out multilineDelim).Trim();
            if (line.Length == 0)
                continue;

            if (inInlineModsArray)
            {
                if (line.Contains('{'))
                    RegisterInlineModEntry(line);
                if (line.Contains(']'))
                    inInlineModsArray = false;
                continue;
            }

            if (line.StartsWith("[[", StringComparison.Ordinal) || line.StartsWith("[", StringComparison.Ordinal))
            {
                if (currentSection.StartsWith("dependencies", StringComparison.OrdinalIgnoreCase))
                    FlushCurrentDependency();
                else if (currentSection.Equals("mods", StringComparison.OrdinalIgnoreCase))
                    FlushExtraModBlock();

                currentSection = line.Trim('[', ']', ' ');
                currentDepOwner = null;
                if (currentSection.Equals("mods", StringComparison.OrdinalIgnoreCase))
                {
                    modsBlockIndex++;
                }
                else if (currentSection.StartsWith("dependencies.", StringComparison.OrdinalIgnoreCase))
                {
                    var owner = currentSection["dependencies.".Length..].Trim().Trim('"', '\'');
                    if (owner.Length > 0)
                        currentDepOwner = owner.ToLowerInvariant();
                }
                continue;
            }

            if (currentSection.Length == 0 &&
                line.StartsWith("mods", StringComparison.OrdinalIgnoreCase))
            {
                var eqIdx = line.IndexOf('=');
                if (eqIdx > 0 && line[..eqIdx].Trim().Equals("mods", StringComparison.OrdinalIgnoreCase))
                {
                    var rhs = line[(eqIdx + 1)..].Trim();
                    if (rhs.StartsWith('['))
                    {
                        if (rhs.Contains('{'))
                            RegisterInlineModEntry(rhs);
                        if (!rhs.Contains(']'))
                            inInlineModsArray = true;
                        continue;
                    }
                }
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
                else
                {
                    if (key.Equals("modId", StringComparison.OrdinalIgnoreCase)) curExtraId ??= val;
                    else if (key.Equals("version", StringComparison.OrdinalIgnoreCase)) curExtraVer ??= val;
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
        else if (currentSection.Equals("mods", StringComparison.OrdinalIgnoreCase))
            FlushExtraModBlock();

        if (string.IsNullOrWhiteSpace(modId))
            return false;

        var primaryModId = modId.Trim().ToLowerInvariant();
        var resolvedVer = ResolveTomlVersion(zip, ver);

        var declaredModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { primaryModId };
        foreach (var (extraId, _) in extraModBlocks)
        {
            if (!string.IsNullOrWhiteSpace(extraId))
                declaredModIds.Add(extraId);
        }

        bool IsDeclaredDepOwner(string? owner) =>
            string.IsNullOrWhiteSpace(owner) || declaredModIds.Contains(owner);

        var mcRanges = rawMcRanges
            .Where(r => IsDeclaredDepOwner(r.OwnerModId))
            .Select(r => r.Range)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var loaders = new List<string>();
        if (hasNeoForgeDep || (modLoaderHeader?.Contains("neoforge", StringComparison.OrdinalIgnoreCase) ?? false))
            loaders.Add("NeoForge");
        if (hasForgeDep || loaders.Count == 0)
            loaders.Add("Forge");
        var distinctLoaders = loaders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? depTargetLoader = distinctLoaders.Count == 1 ? distinctLoaders[0] : null;
        var deps = rawDeps
            .Where(d => IsDeclaredDepOwner(d.OwnerModId))
            .Select(d => new ModDependencyRequirement(d.ModId, d.Range, d.Kind, d.Mandatory, depTargetLoader))
            .ToList();

        var provides = new List<string>();
        var providedVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (extraId, extraVer) in extraModBlocks)
        {
            if (extraId.Length > 0 && !string.Equals(extraId, primaryModId, StringComparison.OrdinalIgnoreCase))
            {
                if (!provides.Contains(extraId, StringComparer.OrdinalIgnoreCase))
                    provides.Add(extraId);
                if (IsUsableVersion(extraVer))
                    providedVersions.TryAdd(extraId, extraVer!);
            }
        }

        var (jarJarPaths, jarJarArtifacts) = ReadForgeJarJarMetadata(zip);
        CollectNestedJarProvides(zip, primaryModId, jarJarPaths, provides, providedVersions);
        foreach (var (artifactId, artifactVer) in jarJarArtifacts)
        {
            if (!string.Equals(artifactId, primaryModId, StringComparison.OrdinalIgnoreCase) &&
                !provides.Contains(artifactId, StringComparer.OrdinalIgnoreCase))
            {
                provides.Add(artifactId);
            }
            if (IsUsableVersion(artifactVer))
                providedVersions.TryAdd(artifactId, artifactVer!);
        }

        metadata = new ModDetailedMetadata
        {
            ModId = primaryModId,
            Name = disp,
            Version = resolvedVer,
            DetectedLoaders = distinctLoaders,
            MinecraftVersionRanges = mcRanges,
            TypedMinecraftVersionRanges = mcRanges.Select(r => new ModMinecraftRange(r, IsMaven: true, TargetLoader: depTargetLoader)).ToList(),
            LoaderDependencyRange = loaderRange ?? loaderVersion,
            Dependencies = deps,
            Provides = provides,
            ProvidedVersions = providedVersions,
            BytecodeJavaMajor = bytecodeJava
        };
        return true;
    }
    private static bool TryParseMcmodInfo(ZipArchiveEntry entry, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        using var doc = JsonDocument.Parse(ReadEntryBounded(entry));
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

            var mcRanges = string.IsNullOrWhiteSpace(mcVersion) ? Array.Empty<string>() : new[] { mcVersion.Trim() };
            var typedMcRanges = Array.Empty<ModMinecraftRange>();
            if (!string.IsNullOrWhiteSpace(mcVersion))
            {
                var trimmedMc = mcVersion.Trim();
                if (!trimmedMc.Contains("${", StringComparison.Ordinal))
                {
                    var isBracketed = trimmedMc.StartsWith('[') || trimmedMc.StartsWith('(');
                    var rangeExpr = isBracketed ? trimmedMc : $"[{trimmedMc}]";
                    typedMcRanges = new[] { new ModMinecraftRange(rangeExpr, IsMaven: true, IsExact: !isBracketed, TargetLoader: "Forge") };
                }
            }

            metadata = new ModDetailedMetadata
            {
                ModId = modId,
                Name = name,
                Version = version,
                DetectedLoaders = new[] { "Forge" },
                MinecraftVersionRanges = mcRanges,
                TypedMinecraftVersionRanges = typedMcRanges,
                BytecodeJavaMajor = bytecodeJava
            };
            return true;
        }

        return false;
    }

    private static bool TryParseBukkitPluginYml(ZipArchiveEntry entry, int? bytecodeJava, out ModDetailedMetadata metadata)
    {
        metadata = new ModDetailedMetadata();
        using var s = new StringReader(ReadEntryTextBounded(entry));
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

    private static string? ExtractInlineTomlField(string inlineLine, string fieldName)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            inlineLine,
            $@"\b{System.Text.RegularExpressions.Regex.Escape(fieldName)}\s*=\s*(?:""([^""]*)""|'([^']*)')",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
    }

    private static string StripTomlCommentAndDetectMultiline(string raw, out string? openedMultilineDelim)
    {
        openedMultilineDelim = null;
        char quoteChar = '\0';
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (quoteChar == '\0')
            {
                if ((c == '"' || c == '\'') && i + 2 < raw.Length && raw[i + 1] == c && raw[i + 2] == c)
                {
                    var delim = c == '"' ? "\"\"\"" : "'''";
                    var closeIdx = raw.IndexOf(delim, i + 3, StringComparison.Ordinal);
                    if (closeIdx < 0)
                    {
                        openedMultilineDelim = delim;
                        return raw[..i];
                    }
                    i = closeIdx + 2;
                    continue;
                }
                if (c is '"' or '\'')
                    quoteChar = c;
                else if (c == '#')
                    return raw[..i];
            }
            else if (c == quoteChar && (quoteChar == '\'' || i == 0 || raw[i - 1] != '\\'))
            {
                quoteChar = '\0';
            }
        }
        return raw;
    }

    private static string StripTomlComment(string raw) => StripTomlCommentAndDetectMultiline(raw, out _);

    private static int? TryReadJarClassJavaMajor(ZipArchive zip)
    {
        const int maxSampledClasses = 32;
        int sampled = 0;
        int? maxJavaMajor = null;
        Span<byte> header = stackalloc byte[8];

        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (!name.EndsWith(".class", StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.StartsWith("META-INF/versions/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.Equals("module-info.class", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("/module-info.class", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                using var stream = entry.Open();
                int offset = 0;
                while (offset < header.Length)
                {
                    int read = stream.Read(header[offset..]);
                    if (read <= 0) break;
                    offset += read;
                }

                if (offset == 8 &&
                    header[0] == 0xCA && header[1] == 0xFE && header[2] == 0xBA && header[3] == 0xBE)
                {
                    int classMajor = (header[6] << 8) | header[7];
                    if (classMajor >= 45)
                    {
                        int javaMajor = classMajor - 44;
                        if (maxJavaMajor == null || javaMajor > maxJavaMajor.Value)
                            maxJavaMajor = javaMajor;
                    }
                    sampled++;
                    if (sampled >= maxSampledClasses)
                        break;
                }
            }
            catch { /* ignore unreadable class entry */ }
        }

        return maxJavaMajor;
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

    private static ModDetailedMetadata MergeMultiLoaderMetadata(IReadOnlyList<ModDetailedMetadata> items)
    {
        var primary = items[0];
        var loaders = new List<string>();
        var mcRanges = new List<string>();
        var typedMcRanges = new List<ModMinecraftRange>();
        var deps = new List<ModDependencyRequirement>();
        var provides = new List<string>();
        var providedVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string modId = primary.ModId;
        string? name = primary.Name;
        string? version = IsUsableVersion(primary.Version) ? primary.Version : null;
        string? loaderRange = primary.LoaderDependencyRange;
        int? declaredJava = primary.DeclaredJavaMajor;
        int? bytecodeJava = primary.BytecodeJavaMajor;

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(item.Name))
                name = item.Name;
            if (version == null && IsUsableVersion(item.Version))
                version = item.Version;
            if (string.IsNullOrWhiteSpace(loaderRange) && !string.IsNullOrWhiteSpace(item.LoaderDependencyRange))
                loaderRange = item.LoaderDependencyRange;
            declaredJava ??= item.DeclaredJavaMajor;
            bytecodeJava ??= item.BytecodeJavaMajor;

            foreach (var l in item.DetectedLoaders)
            {
                if (!loaders.Contains(l, StringComparer.OrdinalIgnoreCase))
                    loaders.Add(l);
            }

            foreach (var r in item.MinecraftVersionRanges)
            {
                if (!mcRanges.Contains(r, StringComparer.OrdinalIgnoreCase))
                    mcRanges.Add(r);
            }

            foreach (var tr in item.TypedMinecraftVersionRanges)
            {
                if (!typedMcRanges.Contains(tr))
                    typedMcRanges.Add(tr);
            }

            deps.AddRange(item.Dependencies);

            if (!string.IsNullOrWhiteSpace(item.ModId) &&
                !string.Equals(item.ModId, modId, StringComparison.OrdinalIgnoreCase) &&
                !provides.Contains(item.ModId, StringComparer.OrdinalIgnoreCase))
            {
                provides.Add(item.ModId);
                if (IsUsableVersion(item.Version))
                    providedVersions.TryAdd(item.ModId, item.Version!.Trim());
            }

            foreach (var p in item.Provides)
            {
                if (!provides.Contains(p, StringComparer.OrdinalIgnoreCase))
                    provides.Add(p);
            }

            foreach (var kv in item.ProvidedVersions)
            {
                if (IsUsableVersion(kv.Value))
                    providedVersions.TryAdd(kv.Key, kv.Value);
            }
        }

        return new ModDetailedMetadata
        {
            ModId = modId,
            Name = name,
            Version = version,
            DetectedLoaders = loaders,
            MinecraftVersionRanges = mcRanges,
            TypedMinecraftVersionRanges = typedMcRanges,
            LoaderDependencyRange = loaderRange,
            Dependencies = deps,
            Provides = provides,
            ProvidedVersions = providedVersions,
            DeclaredJavaMajor = declaredJava,
            BytecodeJavaMajor = bytecodeJava
        };
    }

    private static bool IsUsableVersion(string? version) =>
        !string.IsNullOrWhiteSpace(version) && !version.Contains("${", StringComparison.Ordinal);

    private static string? ResolveTomlVersion(ZipArchive zip, string? rawVersion)
    {
        if (IsUsableVersion(rawVersion))
            return rawVersion!.Trim();

        var manifestVer = TryReadManifestImplementationVersion(zip);
        return IsUsableVersion(manifestVer) ? manifestVer : null;
    }

    private static string? TryReadManifestImplementationVersion(ZipArchive zip)
    {
        var manifest = FindEntry(zip, "META-INF/MANIFEST.MF");
        if (manifest == null)
            return null;

        try
        {
            using var reader = new StringReader(ReadEntryTextBounded(manifest));
            var lines = new List<string>();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.StartsWith(' ') && lines.Count > 0)
                    lines[^1] += line[1..];
                else
                    lines.Add(line);
            }

            string? specVer = null;
            foreach (var entry in lines)
            {
                if (entry.StartsWith("Implementation-Version:", StringComparison.OrdinalIgnoreCase))
                {
                    var val = entry["Implementation-Version:".Length..].Trim();
                    if (IsUsableVersion(val))
                        return val;
                }
                else if (entry.StartsWith("Specification-Version:", StringComparison.OrdinalIgnoreCase))
                {
                    var val = entry["Specification-Version:".Length..].Trim();
                    if (IsUsableVersion(val))
                        specVer ??= val;
                }
            }

            return specVer;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return null;
        }
    }

    private static (List<string> Paths, List<(string ArtifactId, string? Version)> Artifacts) ReadForgeJarJarMetadata(ZipArchive zip)
    {
        var paths = new List<string>();
        var artifacts = new List<(string ArtifactId, string? Version)>();
        var metaEntry = FindEntry(zip, "META-INF/jarjar/metadata.json");
        if (metaEntry == null)
            return (paths, artifacts);

        try
        {
            using var doc = JsonDocument.Parse(ReadEntryBounded(metaEntry));
            if (!doc.RootElement.TryGetProperty("jars", out var jarsEl) || jarsEl.ValueKind != JsonValueKind.Array)
                return (paths, artifacts);

            foreach (var item in jarsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (item.TryGetProperty("path", out var pathEl) && pathEl.ValueKind == JsonValueKind.String)
                {
                    var p = pathEl.GetString()?.Trim().TrimStart('/');
                    if (!string.IsNullOrEmpty(p))
                        paths.Add(p);
                }

                if (item.TryGetProperty("identifier", out var idObj) &&
                    idObj.ValueKind == JsonValueKind.Object &&
                    idObj.TryGetProperty("artifact", out var artEl) &&
                    artEl.ValueKind == JsonValueKind.String)
                {
                    var art = artEl.GetString()?.Trim().ToLowerInvariant();
                    if (!string.IsNullOrEmpty(art))
                    {
                        string? artVer = null;
                        if (item.TryGetProperty("version", out var verObj) &&
                            verObj.ValueKind == JsonValueKind.Object &&
                            verObj.TryGetProperty("artifactVersion", out var avEl) &&
                            avEl.ValueKind == JsonValueKind.String)
                        {
                            artVer = avEl.GetString()?.Trim();
                        }
                        artifacts.Add((art, artVer));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            // Ignore malformed jarjar metadata
        }

        return (paths, artifacts);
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
        const long maxTotalNestedBytes = 64L * 1024 * 1024;
        long totalDecompressedBytes = 0;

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
            if ((entry.FullName.StartsWith("META-INF/jars/", StringComparison.OrdinalIgnoreCase) ||
                 entry.FullName.StartsWith("META-INF/jarjar/", StringComparison.OrdinalIgnoreCase)) &&
                entry.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                seenEntryPaths.Add(entry.FullName))
            {
                nestedEntries.Add(entry);
            }
        }

        foreach (var jarEntry in nestedEntries.Take(maxNestedJars))
        {
            if (totalDecompressedBytes >= maxTotalNestedBytes)
                break;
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
                        totalDecompressedBytes += read;
                        if (totalDecompressedBytes > maxTotalNestedBytes)
                        {
                            totalRead = -1;
                            break;
                        }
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
            if (IsUsableVersion(version))
                providedVersions.TryAdd(clean, version!.Trim());
        }

        var fabric = FindEntry(nestedZip, "fabric.mod.json");
        if (fabric != null)
        {
            using var doc = JsonDocument.Parse(ReadEntryBounded(fabric));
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
        }

        var quilt = FindEntry(nestedZip, "quilt.mod.json");
        if (quilt != null)
        {
            using var doc = JsonDocument.Parse(ReadEntryBounded(quilt));
            if (doc.RootElement.TryGetProperty("quilt_loader", out var ql) && ql.ValueKind == JsonValueKind.Object)
            {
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

        var nestedToml = FindEntry(nestedZip, "META-INF/neoforge.mods.toml") ?? FindEntry(nestedZip, "META-INF/mods.toml");
        if (nestedToml != null)
        {
            ExtractModsTomlIdentifiers(nestedZip, nestedToml, AddProvided);
        }
    }

    private static void ExtractModsTomlIdentifiers(ZipArchive zip, ZipArchiveEntry tomlEntry, Action<string?, string?> addProvided)
    {
        var text = ReadEntryTextBounded(tomlEntry);
        string currentSection = string.Empty;
        string? curId = null;
        string? curVer = null;

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(curId))
                addProvided(curId, ResolveTomlVersion(zip, curVer));
            curId = curVer = null;
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = StripTomlComment(raw).Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("[[", StringComparison.Ordinal) || line.StartsWith("[", StringComparison.Ordinal))
            {
                if (currentSection.Equals("mods", StringComparison.OrdinalIgnoreCase))
                    Flush();
                currentSection = line.Trim('[', ']', ' ');
                continue;
            }

            if (!currentSection.Equals("mods", StringComparison.OrdinalIgnoreCase))
                continue;

            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim().Trim('"', '\'');
            var val = line[(eq + 1)..].Trim().Trim('"', '\'');
            if (key.Equals("modId", StringComparison.OrdinalIgnoreCase)) curId ??= val;
            else if (key.Equals("version", StringComparison.OrdinalIgnoreCase)) curVer ??= val;
        }

        if (currentSection.Equals("mods", StringComparison.OrdinalIgnoreCase))
            Flush();
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive zip, string name) =>
        zip.Entries.FirstOrDefault(e => e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
}
