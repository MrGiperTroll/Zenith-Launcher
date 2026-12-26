using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ZenithLauncher.Services;

/// <summary>
/// Evaluates Fabric/Quilt SemVer predicates and Forge/NeoForge Maven version ranges
/// against Minecraft and dependency version strings.
/// </summary>
public static class ModVersionConstraintEvaluator
{
    public readonly record struct ParsedSemVer(
        int Major,
        int Minor,
        int Patch,
        int PartCount,
        string? PreRelease,
        bool IsSnapshotOrOpaque);

    public static string NormalizeLoaderName(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "fabric" or "fabricloader" or "fabric-loader" => "Fabric",
        "quilt" or "quilt_loader" or "quilt-loader" => "Quilt",
        "neoforge" or "neoforged" => "NeoForge",
        "forge" or "minecraftforge" => "Forge",
        "vanilla" => "Vanilla",
        "optifine" => "OptiFine",
        var other when other.Length > 0 => char.ToUpperInvariant(other[0]) + other[1..],
        _ => string.Empty
    };

    public static bool IsMinecraftSatisfied(
        string actualGameVersion,
        IReadOnlyList<string> ranges,
        IReadOnlyList<string>? detectedLoaders = null)
    {
        if (string.IsNullOrWhiteSpace(actualGameVersion) || ranges == null || ranges.Count == 0)
            return true;

        bool preferMaven = detectedLoaders != null &&
            detectedLoaders.Any(l => l.Equals("Forge", StringComparison.OrdinalIgnoreCase) ||
                                     l.Equals("NeoForge", StringComparison.OrdinalIgnoreCase));

        foreach (var rawRange in ranges)
        {
            var trimmed = rawRange?.Trim() ?? string.Empty;
            if (trimmed.Length == 0 || trimmed == "*")
                return true;

            bool looksMaven = preferMaven || IsMavenSyntax(trimmed);
            bool matched = looksMaven
                ? IsMavenRangeSatisfied(actualGameVersion, trimmed)
                : IsFabricRangeSatisfied(actualGameVersion, trimmed);

            if (matched)
                return true;
        }

        return false;
    }

    public static bool IsFabricRangeSatisfied(string actualVersion, IReadOnlyList<string> orExpressions)
    {
        if (orExpressions == null || orExpressions.Count == 0)
            return true;

        foreach (var expr in orExpressions)
        {
            if (IsFabricRangeSatisfied(actualVersion, expr))
                return true;
        }
        return false;
    }

    public static bool IsFabricRangeSatisfied(string actualVersion, string? expression)
    {
        if (string.IsNullOrWhiteSpace(actualVersion))
            return false;

        var raw = (expression ?? string.Empty).Trim();
        if (raw.Length == 0 || raw == "*")
            return true;

        // Split OR clauses ("||")
        var orGroups = raw.Split("||", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var group in orGroups)
        {
            var andClauses = group.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (andClauses.Length == 0)
                continue;

            bool allTrue = true;
            foreach (var clause in andClauses)
            {
                if (!EvaluateFabricPredicate(actualVersion, clause))
                {
                    allTrue = false;
                    break;
                }
            }

            if (allTrue)
                return true;
        }

        return false;
    }

    public static bool IsMavenRangeSatisfied(string actualVersion, string? rangeSpec)
    {
        if (string.IsNullOrWhiteSpace(actualVersion))
            return false;

        var raw = (rangeSpec ?? string.Empty).Trim();
        if (raw.Length == 0 || raw == "*")
            return true;

        if (!IsMavenSyntax(raw))
        {
            // Some Forge/NeoForge mods (e.g. Noisium) write SemVer comparator ranges like ">=1.20 <=1.20.1"
            // inside mods.toml instead of Maven bracket syntax; evaluate those with the SemVer predicate engine.
            if (LooksLikeSemVerPredicate(raw))
                return IsFabricRangeSatisfied(actualVersion, raw);

            // Bare version in Forge/NeoForge mods.toml acts as Maven soft requirement (>= version)
            // unless exact comparison requested; evaluate as >= soft lower bound.
            return CompareVersions(actualVersion, raw) >= 0;
        }

        var intervals = SplitMavenIntervals(raw);
        if (intervals.Count == 0)
            return false;

        foreach (var interval in intervals)
        {
            if (EvaluateSingleMavenInterval(actualVersion, interval))
                return true;
        }

        return false;
    }

    public static int CompareVersions(string? left, string? right)
    {
        var a = ParseSemVer(left);
        var b = ParseSemVer(right);

        if (a.IsSnapshotOrOpaque || b.IsSnapshotOrOpaque)
            return string.Compare(left?.Trim() ?? "", right?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);

        int c = a.Major.CompareTo(b.Major);
        if (c != 0) return c;
        c = a.Minor.CompareTo(b.Minor);
        if (c != 0) return c;
        c = a.Patch.CompareTo(b.Patch);
        if (c != 0) return c;

        bool aPre = !string.IsNullOrEmpty(a.PreRelease);
        bool bPre = !string.IsNullOrEmpty(b.PreRelease);
        if (!aPre && !bPre) return 0;
        if (!aPre && bPre) return 1;
        if (aPre && !bPre) return -1;

        return ComparePreReleaseTokens(a.PreRelease!, b.PreRelease!);
    }

    public static IReadOnlyList<string> ExtractConcreteVersionsHint(string? rangeSpec)
    {
        if (string.IsNullOrWhiteSpace(rangeSpec))
            return Array.Empty<string>();

        var matches = Regex.Matches(rangeSpec, @"\d+\.\d+(?:\.\d+)?");
        return matches.Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static ParsedSemVer ParseSemVer(string? version)
    {
        var raw = (version ?? string.Empty).Trim();
        if (raw.StartsWith('v') || raw.StartsWith('V'))
            raw = raw[1..];

        var plusIdx = raw.IndexOf('+');
        if (plusIdx >= 0)
            raw = raw[..plusIdx];

        if (raw.Length == 0 || Regex.IsMatch(raw, @"^\d{2}w\d{2}[a-z]$", RegexOptions.IgnoreCase))
            return new ParsedSemVer(0, 0, 0, 0, raw, true);

        string? pre = null;
        var dashIdx = raw.IndexOf('-');
        var core = dashIdx >= 0 ? raw[..dashIdx] : raw;
        if (dashIdx >= 0 && dashIdx + 1 < raw.Length)
            pre = raw[(dashIdx + 1)..];

        var parts = core.Split('.');
        if (parts.Length == 0 || !int.TryParse(parts[0], out var maj))
            return new ParsedSemVer(0, 0, 0, 0, raw, true);

        int min = 0, pat = 0;
        if (parts.Length >= 2 && !int.TryParse(parts[1], out min))
            return new ParsedSemVer(0, 0, 0, 0, raw, true);
        if (parts.Length >= 3 && !int.TryParse(parts[2], out pat))
        {
            // Keep pre-release if suffix stuck on patch like 1.20.4rc1
            var patchMatch = Regex.Match(parts[2], @"^(\d+)(.+)$");
            if (patchMatch.Success)
            {
                pat = int.Parse(patchMatch.Groups[1].Value);
                pre = pre == null ? patchMatch.Groups[2].Value.TrimStart('.') : $"{patchMatch.Groups[2].Value}.{pre}";
            }
            else
            {
                return new ParsedSemVer(0, 0, 0, 0, raw, true);
            }
        }

        return new ParsedSemVer(maj, min, pat, Math.Min(parts.Length, 3), pre, false);
    }

    private static bool IsMavenSyntax(string s) =>
        s.StartsWith('[') || s.StartsWith('(') || s.Contains(',') && (s.Contains('[') || s.Contains('(') || s.Contains(']') || s.Contains(')'));

    private static bool LooksLikeSemVerPredicate(string s) =>
        s.StartsWith('>') || s.StartsWith('<') || s.StartsWith('=') || s.StartsWith('~') || s.StartsWith('^') ||
        s.Contains("||", StringComparison.Ordinal) || s.Contains(' ') ||
        s.EndsWith(".x", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".*", StringComparison.OrdinalIgnoreCase);

    private static bool EvaluateFabricPredicate(string actual, string predicate)
    {
        var p = predicate.Trim();
        if (p == "*" || p == "x" || p == "X")
            return true;

        if (p.StartsWith(">=", StringComparison.Ordinal))
        {
            var target = p[2..].Trim();
            return TryParseWildcardBounds(target, out var wLow, out _, out _)
                ? CompareVersions(actual, wLow) >= 0
                : CompareVersions(actual, target) >= 0;
        }
        if (p.StartsWith("<=", StringComparison.Ordinal))
        {
            var target = p[2..].Trim();
            return TryParseWildcardBounds(target, out _, out var wHigh, out _)
                ? CompareVersions(actual, wHigh) < 0
                : CompareVersions(actual, target) <= 0;
        }
        if (p.StartsWith('>') || p.StartsWith('<') || p.StartsWith('='))
        {
            char op = p[0];
            var target = p[1..].Trim();
            if (op == '=')
                return EvaluateWildcardOrExact(actual, target);
            if (TryParseWildcardBounds(target, out var wLow, out var wHigh, out _))
            {
                return op == '>'
                    ? CompareVersions(actual, wHigh) >= 0
                    : CompareVersions(actual, wLow) < 0;
            }
            int cmp = CompareVersions(actual, target);
            return op == '>' ? cmp > 0 : cmp < 0;
        }

        if (p.StartsWith('~'))
        {
            var targetRaw = p[1..].Trim();
            if (TryParseWildcardBounds(targetRaw, out var wLow, out var wHigh, out _))
                return CompareVersions(actual, wLow) >= 0 && CompareVersions(actual, wHigh) < 0;

            var target = ParseSemVer(targetRaw);
            if (target.IsSnapshotOrOpaque)
                return string.Equals(actual.Trim(), targetRaw, StringComparison.OrdinalIgnoreCase);

            var upper = target.PartCount <= 1
                ? $"{target.Major + 1}.0.0"
                : $"{target.Major}.{target.Minor + 1}.0";
            return CompareVersions(actual, targetRaw) >= 0 && CompareVersions(actual, upper) < 0;
        }

        if (p.StartsWith('^'))
        {
            var targetRaw = p[1..].Trim();
            string effectiveTarget = targetRaw;
            bool isWildcard = TryParseWildcardBounds(targetRaw, out var wLow, out _, out int partCount);
            if (isWildcard)
                effectiveTarget = wLow;

            var target = ParseSemVer(effectiveTarget);
            if (target.IsSnapshotOrOpaque)
                return string.Equals(actual.Trim(), targetRaw, StringComparison.OrdinalIgnoreCase);

            if (partCount <= 0)
                partCount = target.PartCount;

            string upper;
            if (target.Major > 0)
                upper = $"{target.Major + 1}.0.0";
            else if (partCount >= 2 && (target.Minor > 0 || isWildcard))
                upper = $"0.{target.Minor + 1}.0";
            else if (partCount == 1)
                upper = "1.0.0";
            else
                upper = $"0.0.{target.Patch + 1}";

            return CompareVersions(actual, effectiveTarget) >= 0 && CompareVersions(actual, upper) < 0;
        }

        return EvaluateWildcardOrExact(actual, p);
    }

    private static bool TryParseWildcardBounds(string raw, out string lower, out string upperExclusive, out int prefixPartCount)
    {
        lower = string.Empty;
        upperExclusive = string.Empty;
        prefixPartCount = 0;

        var trim = raw.Trim();
        if (trim.StartsWith('v') || trim.StartsWith('V'))
            trim = trim[1..];

        bool hadWildcard = false;
        while (trim.EndsWith(".x", StringComparison.OrdinalIgnoreCase) ||
               trim.EndsWith(".*", StringComparison.OrdinalIgnoreCase))
        {
            hadWildcard = true;
            trim = trim[..^2];
        }
        if (!hadWildcard || trim.Length == 0)
            return false;

        var parsed = ParseSemVer(trim);
        if (parsed.IsSnapshotOrOpaque)
            return false;

        prefixPartCount = parsed.PartCount;
        if (parsed.PartCount <= 1)
        {
            lower = $"{parsed.Major}.0.0";
            upperExclusive = $"{parsed.Major + 1}.0.0";
        }
        else
        {
            lower = $"{parsed.Major}.{parsed.Minor}.0";
            upperExclusive = $"{parsed.Major}.{parsed.Minor + 1}.0";
        }
        return true;
    }

    private static bool EvaluateWildcardOrExact(string actual, string pattern)
    {
        var trim = pattern.Trim();
        if (trim.EndsWith(".x", StringComparison.OrdinalIgnoreCase) ||
            trim.EndsWith(".*", StringComparison.OrdinalIgnoreCase))
        {
            var prefix = trim[..^2];
            var parsedActual = ParseSemVer(actual);
            var parsedPrefix = ParseSemVer(prefix);
            if (!parsedActual.IsSnapshotOrOpaque && !parsedPrefix.IsSnapshotOrOpaque)
            {
                if (parsedPrefix.PartCount == 1)
                    return parsedActual.Major == parsedPrefix.Major;
                return parsedActual.Major == parsedPrefix.Major && parsedActual.Minor == parsedPrefix.Minor;
            }
            return actual.Trim().Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                   actual.Trim().StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase);
        }

        return CompareVersions(actual, trim) == 0;
    }

    private static List<string> SplitMavenIntervals(string raw)
    {
        var intervals = new List<string>();
        int start = -1;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if ((c == '[' || c == '(') && start < 0)
            {
                start = i;
            }
            else if ((c == ']' || c == ')') && start >= 0)
            {
                intervals.Add(raw[start..(i + 1)]);
                start = -1;
            }
        }
        return intervals;
    }

    private static bool EvaluateSingleMavenInterval(string actual, string interval)
    {
        if (interval.Length < 2)
            return false;

        bool minInclusive = interval[0] == '[';
        bool maxInclusive = interval[^1] == ']';
        var inner = interval[1..^1].Trim();

        var commaIdx = inner.IndexOf(',');
        if (commaIdx < 0)
        {
            // Single pinned version like [1.20.1]
            return minInclusive && maxInclusive && CompareVersions(actual, inner) == 0;
        }

        var lower = inner[..commaIdx].Trim();
        var upper = inner[(commaIdx + 1)..].Trim();

        if (lower.Length > 0)
        {
            int cmp = CompareVersions(actual, lower);
            if (minInclusive ? cmp < 0 : cmp <= 0)
                return false;
        }

        if (upper.Length > 0)
        {
            int cmp = CompareVersions(actual, upper);
            if (maxInclusive ? cmp > 0 : cmp >= 0)
                return false;
        }

        return true;
    }

    private static int ComparePreReleaseTokens(string left, string right)
    {
        var lParts = left.Split('.');
        var rParts = right.Split('.');
        int count = Math.Max(lParts.Length, rParts.Length);
        for (int i = 0; i < count; i++)
        {
            if (i >= lParts.Length) return -1;
            if (i >= rParts.Length) return 1;

            bool lNum = int.TryParse(lParts[i], out int li);
            bool rNum = int.TryParse(rParts[i], out int ri);
            int cmp = (lNum, rNum) switch
            {
                (true, true) => li.CompareTo(ri),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.Compare(lParts[i], rParts[i], StringComparison.OrdinalIgnoreCase)
            };
            if (cmp != 0)
                return cmp;
        }
        return 0;
    }
}
