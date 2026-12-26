using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

public enum CompatibilityIssueKind
{
    WrongLoader,
    IncompatibleMinecraftVersion,
    MissingDependency,
    BrokenDependencyConstraint,
    IncompatibleModConflict
}

public sealed class ModCompatibilityIssue
{
    public string FileName { get; init; } = string.Empty;
    public string? ConflictingFileName { get; init; }
    public string ModId { get; init; } = string.Empty;
    public string ModName { get; init; } = string.Empty;
    public string InstalledVersion { get; init; } = string.Empty;
    public CompatibilityIssueKind Kind { get; init; }
    public string Reason { get; init; } = string.Empty;
    public IReadOnlyList<string> DetectedLoaders { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ExpectedMinecraftRanges { get; init; } = Array.Empty<string>();
    public string? RequiredModId { get; init; }
    public string? RequiredVersionRange { get; init; }
}

public sealed class ModCompatibilityAuditReport
{
    public string InstanceGameVersion { get; init; } = string.Empty;
    public string InstanceLoader { get; init; } = string.Empty;
    public int TotalEnabledMods { get; init; }
    public int CompatibleModsCount { get; init; }
    public int IncompatibleModsCount { get; init; }
    public int UnknownModsCount { get; init; }
    public string? DominantLoader { get; init; }
    public double DominantLoaderShare { get; init; }
    public string? DominantMinecraftVersion { get; init; }
    public double DominantVersionShare { get; init; }
    public bool IsWholeModpackMismatch { get; init; }
    public IReadOnlyList<ModCompatibilityIssue> Issues { get; init; } = Array.Empty<ModCompatibilityIssue>();
}

/// <summary>
/// Audits enabled jars inside an instance's mods directory against the configured Minecraft
/// version and loader, separating isolated mod problems from full modpack version/loader mismatches.
/// </summary>
public static class ModCompatibilityAuditService
{
    private static readonly string[] PlatformDependencyIds =
    {
        "minecraft", "fabricloader", "fabric-loader", "quilt_loader", "quilt-loader",
        "forge", "neoforge", "neoforged", "java", "fml", "lowcodefml", "mclanguage"
    };

    private static readonly string[] BaselineCandidateMcVersions =
    {
        "1.21.5", "1.21.4", "1.21.3", "1.21.1", "1.21",
        "1.20.6", "1.20.4", "1.20.1", "1.19.4", "1.19.2",
        "1.18.2", "1.16.5", "1.12.2"
    };

    private sealed class ScannedModEntry
    {
        public string FileName { get; init; } = string.Empty;
        public ModDetailedMetadata Metadata { get; init; } = null!;
    }

    public static ModCompatibilityAuditReport AnalyzeInstance(InstanceModel instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var modsDir = Path.Combine(instance.Path ?? string.Empty, "mods");
        return AnalyzeDirectory(modsDir, instance.Version, instance.LoaderType);
    }

    public static ModCompatibilityAuditReport AnalyzeDirectory(
        string modsDir,
        string? instanceGameVersion,
        string? instanceLoader)
    {
        var gameVer = (instanceGameVersion ?? string.Empty).Trim();
        var loader = ModVersionConstraintEvaluator.NormalizeLoaderName(instanceLoader);
        if (string.IsNullOrEmpty(loader))
            loader = "Vanilla";

        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir))
        {
            return new ModCompatibilityAuditReport
            {
                InstanceGameVersion = gameVer,
                InstanceLoader = loader
            };
        }

        var entries = new List<ScannedModEntry>();
        int unknownCount = 0;

        foreach (var file in Directory.EnumerateFiles(modsDir, "*.jar", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            if (!ModMetaReader.TryReadDetailedMetadata(file, out var meta))
            {
                unknownCount++;
                continue;
            }

            entries.Add(new ScannedModEntry
            {
                FileName = name,
                Metadata = meta
            });
        }

        if (entries.Count == 0 && unknownCount == 0)
        {
            return new ModCompatibilityAuditReport
            {
                InstanceGameVersion = gameVer,
                InstanceLoader = loader
            };
        }

        // Index installed enabled mod IDs and aliases ("provides" + Fabric/Quilt/Forge JiJ submodules) for dependency validation.
        // Keep ALL versions per modId so duplicate/coexisting jars never hide a newer compatible version.
        var installedVersions = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var installedFilesByModId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void AddInstalled(string id, string version, string fileName)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            if (!installedVersions.TryGetValue(id, out var list))
            {
                list = new List<string>(1);
                installedVersions[id] = list;
            }
            if (!list.Contains(version, StringComparer.OrdinalIgnoreCase))
                list.Add(version);
            installedFilesByModId.TryAdd(id, fileName);
        }

        foreach (var e in entries)
        {
            var ver = e.Metadata.Version ?? string.Empty;
            AddInstalled(e.Metadata.ModId, ver, e.FileName);
            foreach (var alias in e.Metadata.Provides)
            {
                var aliasVer = e.Metadata.ProvidedVersions.TryGetValue(alias, out var providedVer) &&
                               !string.IsNullOrWhiteSpace(providedVer)
                    ? providedVer
                    : ver;
                AddInstalled(alias, aliasVer, e.FileName);
            }
        }

        var issues = new List<ModCompatibilityIssue>();
        var incompatibleFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var e in entries)
        {
            var m = e.Metadata;
            var displayName = !string.IsNullOrWhiteSpace(m.Name) ? m.Name! : m.ModId;

            if (!IsLoaderCompatible(loader, m.DetectedLoaders))
            {
                incompatibleFiles.Add(e.FileName);
                issues.Add(new ModCompatibilityIssue
                {
                    FileName = e.FileName,
                    ModId = m.ModId,
                    ModName = displayName,
                    InstalledVersion = m.Version ?? string.Empty,
                    Kind = CompatibilityIssueKind.WrongLoader,
                    Reason = $"Mod '{displayName}' targets {string.Join("/", m.DetectedLoaders)}, but profile uses {loader}.",
                    DetectedLoaders = m.DetectedLoaders,
                    ExpectedMinecraftRanges = m.MinecraftVersionRanges
                });
                continue;
            }

            if (!string.IsNullOrEmpty(gameVer) && !IsMetadataMinecraftSatisfied(gameVer, m, loader))
            {
                var applicableRanges = GetApplicableMinecraftRangeLabels(m, loader);
                incompatibleFiles.Add(e.FileName);
                issues.Add(new ModCompatibilityIssue
                {
                    FileName = e.FileName,
                    ModId = m.ModId,
                    ModName = displayName,
                    InstalledVersion = m.Version ?? string.Empty,
                    Kind = CompatibilityIssueKind.IncompatibleMinecraftVersion,
                    Reason = $"Mod '{displayName}' requires Minecraft {string.Join(" | ", applicableRanges)}, profile has {gameVer}.",
                    DetectedLoaders = m.DetectedLoaders,
                    ExpectedMinecraftRanges = applicableRanges
                });
                continue;
            }

            foreach (var conflict in m.Dependencies.Where(d => d.Kind == "conflicts" && IsDependencyApplicableToLoader(d.TargetLoader, loader)))
            {
                if (!installedVersions.TryGetValue(conflict.ModId, out var installedConfVers))
                    continue;

                bool useMavenForConflict = !string.IsNullOrWhiteSpace(conflict.TargetLoader)
                    ? conflict.TargetLoader.Equals("Forge", StringComparison.OrdinalIgnoreCase) ||
                      conflict.TargetLoader.Equals("NeoForge", StringComparison.OrdinalIgnoreCase)
                    : m.DetectedLoaders.Any(l => l.Equals("Forge", StringComparison.OrdinalIgnoreCase) ||
                                                 l.Equals("NeoForge", StringComparison.OrdinalIgnoreCase));
                var matchedConfVer = installedConfVers.FirstOrDefault(v =>
                    useMavenForConflict
                        ? ModVersionConstraintEvaluator.IsMavenRangeSatisfied(v, conflict.VersionRange)
                        : ModVersionConstraintEvaluator.IsFabricRangeSatisfied(v, conflict.VersionRange));
                if (matchedConfVer == null)
                    continue;

                installedFilesByModId.TryGetValue(conflict.ModId, out var conflictingFileName);
                var targetFileToMark = !string.IsNullOrWhiteSpace(conflictingFileName)
                    ? conflictingFileName
                    : e.FileName;
                incompatibleFiles.Add(targetFileToMark);
                issues.Add(new ModCompatibilityIssue
                {
                    FileName = e.FileName,
                    ConflictingFileName = conflictingFileName,
                    ModId = m.ModId,
                    ModName = displayName,
                    InstalledVersion = m.Version ?? string.Empty,
                    Kind = CompatibilityIssueKind.IncompatibleModConflict,
                    Reason = $"Mod '{displayName}' conflicts with installed mod '{conflict.ModId}' ({conflict.VersionRange}; installed '{matchedConfVer}').",
                    DetectedLoaders = m.DetectedLoaders,
                    RequiredModId = conflict.ModId,
                    RequiredVersionRange = conflict.VersionRange
                });
            }

            foreach (var dep in m.Dependencies.Where(d => d.IsMandatory && d.Kind == "depends" && IsDependencyApplicableToLoader(d.TargetLoader, loader)))
            {
                if (IsPlatformDependency(dep.ModId))
                    continue;

                if (!installedVersions.TryGetValue(dep.ModId, out var installedDepVers))
                {
                    incompatibleFiles.Add(e.FileName);
                    issues.Add(new ModCompatibilityIssue
                    {
                        FileName = e.FileName,
                        ModId = m.ModId,
                        ModName = displayName,
                        InstalledVersion = m.Version ?? string.Empty,
                        Kind = CompatibilityIssueKind.MissingDependency,
                        Reason = $"Mod '{displayName}' requires missing dependency '{dep.ModId}' ({dep.VersionRange}).",
                        DetectedLoaders = m.DetectedLoaders,
                        RequiredModId = dep.ModId,
                        RequiredVersionRange = dep.VersionRange
                    });
                    break;
                }

                if (!string.IsNullOrWhiteSpace(dep.VersionRange) &&
                    !dep.VersionRange.Contains("${", StringComparison.Ordinal) &&
                    dep.VersionRange != "*")
                {
                    bool anySatisfies = installedDepVers.Any(v =>
                        string.IsNullOrWhiteSpace(v) ||
                        v.Contains("${", StringComparison.Ordinal) ||
                        IsDependencyRangeSatisfied(v, dep.VersionRange, dep.TargetLoader, m.DetectedLoaders, gameVer));

                    if (!anySatisfies)
                    {
                        var shownVer = installedDepVers.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;
                        incompatibleFiles.Add(e.FileName);
                        issues.Add(new ModCompatibilityIssue
                        {
                            FileName = e.FileName,
                            ModId = m.ModId,
                            ModName = displayName,
                            InstalledVersion = m.Version ?? string.Empty,
                            Kind = CompatibilityIssueKind.BrokenDependencyConstraint,
                            Reason = $"Mod '{displayName}' requires '{dep.ModId}' ({dep.VersionRange}), installed '{shownVer}'.",
                            DetectedLoaders = m.DetectedLoaders,
                            RequiredModId = dep.ModId,
                            RequiredVersionRange = dep.VersionRange
                        });
                        break;
                    }
                }
            }
        }

        var (domLoader, domLoaderShare) = ComputeDominantLoader(entries);
        var (domVersion, domVersionShare, currentVersionShare) = ComputeDominantMinecraftVersion(entries, gameVer);

        int totalEnabled = entries.Count + unknownCount;
        int incompatibleCount = incompatibleFiles.Count;
        int knownSignals = entries.Count;

        bool loaderMismatchWhole = !string.IsNullOrEmpty(domLoader) &&
                                   !string.Equals(domLoader, loader, StringComparison.OrdinalIgnoreCase) &&
                                   domLoaderShare >= 0.60;

        bool versionMismatchWhole = !string.IsNullOrEmpty(domVersion) &&
                                    !string.Equals(domVersion, gameVer, StringComparison.OrdinalIgnoreCase) &&
                                    domVersionShare >= 0.60 &&
                                    currentVersionShare < 0.40;

        bool isWholeMismatch = totalEnabled >= 3 &&
                               knownSignals >= 2 &&
                               incompatibleCount >= Math.Max(2, (int)Math.Ceiling(knownSignals * 0.60)) &&
                               (loaderMismatchWhole || versionMismatchWhole);

        return new ModCompatibilityAuditReport
        {
            InstanceGameVersion = gameVer,
            InstanceLoader = loader,
            TotalEnabledMods = totalEnabled,
            CompatibleModsCount = Math.Max(0, entries.Count - incompatibleCount),
            IncompatibleModsCount = incompatibleCount,
            UnknownModsCount = unknownCount,
            DominantLoader = domLoader,
            DominantLoaderShare = domLoaderShare,
            DominantMinecraftVersion = domVersion,
            DominantVersionShare = domVersionShare,
            IsWholeModpackMismatch = isWholeMismatch,
            Issues = issues
        };
    }

    private static bool IsLoaderCompatible(string instanceLoader, IReadOnlyList<string> detectedLoaders)
    {
        if (detectedLoaders.Count == 0)
            return true;

        if (instanceLoader.Equals("Vanilla", StringComparison.OrdinalIgnoreCase) ||
            instanceLoader.Equals("OptiFine", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var dl in detectedLoaders)
        {
            if (dl.Equals(instanceLoader, StringComparison.OrdinalIgnoreCase))
                return true;

            // Quilt supports Fabric mods natively
            if (instanceLoader.Equals("Quilt", StringComparison.OrdinalIgnoreCase) &&
                dl.Equals("Fabric", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDependencyApplicableToLoader(string? targetLoader, string instanceLoader) =>
        string.IsNullOrWhiteSpace(targetLoader) || IsLoaderCompatible(instanceLoader, new[] { targetLoader });

    private static bool IsMetadataMinecraftSatisfied(string gameVer, ModDetailedMetadata metadata, string? instanceLoader)
    {
        if (metadata.TypedMinecraftVersionRanges.Count > 0)
        {
            var applicable = string.IsNullOrWhiteSpace(instanceLoader)
                ? metadata.TypedMinecraftVersionRanges
                : metadata.TypedMinecraftVersionRanges.Where(r => IsDependencyApplicableToLoader(r.TargetLoader, instanceLoader)).ToList();
            if (applicable.Count == 0)
                return true;

            foreach (var entry in applicable)
            {
                var trimmed = entry.Range?.Trim() ?? string.Empty;
                if (trimmed.Length == 0 || trimmed == "*" || trimmed.Contains("${", StringComparison.Ordinal))
                    return true;
                bool matched = entry.IsMaven
                    ? ModVersionConstraintEvaluator.IsMavenRangeSatisfied(gameVer, trimmed)
                    : ModVersionConstraintEvaluator.IsFabricRangeSatisfied(gameVer, trimmed);
                if (matched)
                    return true;
            }
            return false;
        }

        return metadata.MinecraftVersionRanges.Count == 0 ||
               ModVersionConstraintEvaluator.IsMinecraftSatisfied(gameVer, metadata.MinecraftVersionRanges, metadata.DetectedLoaders);
    }

    private static IReadOnlyList<string> GetApplicableMinecraftRangeLabels(ModDetailedMetadata metadata, string instanceLoader)
    {
        if (metadata.TypedMinecraftVersionRanges.Count > 0)
        {
            var applicable = metadata.TypedMinecraftVersionRanges
                .Where(r => IsDependencyApplicableToLoader(r.TargetLoader, instanceLoader))
                .Select(r => r.Range)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (applicable.Count > 0)
                return applicable;
        }
        return metadata.MinecraftVersionRanges;
    }

    private static bool IsPlatformDependency(string modId) =>
        PlatformDependencyIds.Any(p => p.Equals(modId, StringComparison.OrdinalIgnoreCase));

    private static bool IsDependencyRangeSatisfied(
        string installedVer,
        string rangeSpec,
        string? targetLoader,
        IReadOnlyList<string> loaders,
        string? gameVer = null)
    {
        bool preferMaven = !string.IsNullOrWhiteSpace(targetLoader)
            ? targetLoader.Equals("Forge", StringComparison.OrdinalIgnoreCase) ||
              targetLoader.Equals("NeoForge", StringComparison.OrdinalIgnoreCase)
            : loaders.Any(l =>
                l.Equals("Forge", StringComparison.OrdinalIgnoreCase) ||
                l.Equals("NeoForge", StringComparison.OrdinalIgnoreCase));

        bool Check(string candidate) => preferMaven
            ? ModVersionConstraintEvaluator.IsMavenRangeSatisfied(candidate, rangeSpec)
            : ModVersionConstraintEvaluator.IsFabricRangeSatisfied(candidate, rangeSpec);

        if (Check(installedVer))
            return true;

        // Many Forge mods prefix their version with the Minecraft version (e.g. "1.20.1-3.16.3" for Iron's Spellbooks
        // or "1.20.1-1.2.0-hotfix2" for TACZ) while dependents check "[3.14.0,)" or "[1.1.7,)".
        var trimmed = installedVer.Trim();
        if (!string.IsNullOrWhiteSpace(gameVer) &&
            trimmed.StartsWith(gameVer + "-", StringComparison.OrdinalIgnoreCase) &&
            trimmed.Length > gameVer.Length + 1 &&
            char.IsDigit(trimmed[gameVer.Length + 1]))
        {
            if (Check(trimmed[(gameVer.Length + 1)..]))
                return true;
        }

        var dashIdx = trimmed.IndexOf('-');
        if (dashIdx > 0 && dashIdx + 1 < trimmed.Length && char.IsDigit(trimmed[dashIdx + 1]))
        {
            var prefix = trimmed[..dashIdx];
            if (prefix.StartsWith("1.", StringComparison.Ordinal) && Check(trimmed[(dashIdx + 1)..]))
                return true;
        }

        return false;
    }

    private static (string? Loader, double Share) ComputeDominantLoader(IReadOnlyList<ScannedModEntry> entries)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int withLoader = 0;

        foreach (var e in entries)
        {
            if (e.Metadata.DetectedLoaders.Count == 0)
                continue;
            withLoader++;
            foreach (var l in e.Metadata.DetectedLoaders.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                counts[l] = counts.TryGetValue(l, out int cur) ? cur + 1 : 1;
            }
        }

        if (withLoader == 0 || counts.Count == 0)
            return (null, 0.0);

        var best = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).First();
        return (best.Key, (double)best.Value / withLoader);
    }

    private static (string? DominantVersion, double DominantShare, double CurrentShare) ComputeDominantMinecraftVersion(
        IReadOnlyList<ScannedModEntry> entries,
        string currentVersion)
    {
        var knownMc = entries.Where(e => e.Metadata.MinecraftVersionRanges.Count > 0).ToList();
        if (knownMc.Count == 0)
            return (null, 0.0, 1.0);

        var candidates = new HashSet<string>(BaselineCandidateMcVersions, StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(currentVersion))
            candidates.Add(currentVersion);

        foreach (var e in knownMc)
        {
            foreach (var range in e.Metadata.MinecraftVersionRanges)
            {
                foreach (var hint in ModVersionConstraintEvaluator.ExtractConcreteVersionsHint(range))
                    candidates.Add(hint);
            }
        }

        string? bestVer = null;
        int bestMatches = -1;
        int currentMatches = 0;

        foreach (var cand in candidates)
        {
            int hits = knownMc.Count(e => IsMetadataMinecraftSatisfied(cand, e.Metadata, instanceLoader: null));

            if (string.Equals(cand, currentVersion, StringComparison.OrdinalIgnoreCase))
                currentMatches = hits;

            if (hits > bestMatches ||
                (hits == bestMatches && string.Equals(cand, currentVersion, StringComparison.OrdinalIgnoreCase)))
            {
                bestMatches = hits;
                bestVer = cand;
            }
        }

        return (bestVer, (double)bestMatches / knownMc.Count, (double)currentMatches / knownMc.Count);
    }
}
