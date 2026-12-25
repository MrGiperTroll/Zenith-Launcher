using System;
using System.Collections.Generic;
using System.IO;

namespace ZenithLauncher.Services;

/// <summary>
/// Windows path validation, reserved device-name checks, ADS detection,
/// containment guards, and ancestor-aware reparse-point resolution.
/// </summary>
public static class WindowsPathSafety
{
    private const int MaxInstanceIdLength = 64;
    private const int DefaultMaxReparseHops = 16;

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly HashSet<char> InvalidSegmentChars = BuildInvalidSegmentChars();

    private static HashSet<char> BuildInvalidSegmentChars()
    {
        var set = new HashSet<char>(Path.GetInvalidFileNameChars())
        {
            '/', '\\', ':', '\0'
        };
        for (char c = '\0'; c < ' '; c++)
            set.Add(c);
        return set;
    }

    public static bool IsWindowsReservedName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        var trimmed = name.Trim().TrimEnd('.', ' ');
        if (trimmed.Length == 0)
            return false;

        var dotIndex = trimmed.IndexOf('.');
        var stem = (dotIndex >= 0 ? trimmed[..dotIndex] : trimmed).TrimEnd(' ');
        return ReservedDeviceNames.Contains(stem);
    }

    public static bool HasAlternateDataStream(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        int startIdx = 0;
        if (path.Length >= 3 &&
            char.IsAsciiLetter(path[0]) &&
            path[1] == ':' &&
            (path[2] == '\\' || path[2] == '/'))
        {
            startIdx = 3;
        }
        else if (path.Length >= 7 &&
                 (path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                  path.StartsWith(@"\\.\", StringComparison.Ordinal)) &&
                 char.IsAsciiLetter(path[4]) &&
                 path[5] == ':' &&
                 (path[6] == '\\' || path[6] == '/'))
        {
            startIdx = 7;
        }

        return path.IndexOf(':', startIdx) >= 0;
    }

    public static bool IsSinglePathSegment(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
            return false;

        if (segment is "." or "..")
            return false;

        if (segment[^1] is '.' or ' ')
            return false;

        foreach (var c in segment)
        {
            if (InvalidSegmentChars.Contains(c))
                return false;
        }

        return !IsWindowsReservedName(segment);
    }

    public static bool IsValidInstanceId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxInstanceIdLength)
            return false;

        if (id[0] == '.' || id[^1] == '.')
            return false;

        if (id.Contains("..", StringComparison.Ordinal))
            return false;

        foreach (var c in id)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                return false;
        }

        return !IsWindowsReservedName(id);
    }

    public static string SanitizeSegment(string? name, string fallback = "item")
    {
        if (string.IsNullOrWhiteSpace(name))
            return fallback;

        var trimmed = name.Trim();
        var chars = new char[trimmed.Length];
        for (int i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            chars[i] = InvalidSegmentChars.Contains(c) ? '_' : c;
        }

        var cleaned = new string(chars).TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
            return fallback;

        if (IsWindowsReservedName(cleaned))
            cleaned = "_" + cleaned;

        return cleaned;
    }

    public static string NormalizeFullPath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public static bool IsDirectChildOf(string? candidate, string? parent)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(parent))
            return false;

        if (HasAlternateDataStream(candidate) || HasAlternateDataStream(parent))
            return false;

        try
        {
            var candFull = NormalizeFullPath(candidate);
            var parentFull = NormalizeFullPath(parent);
            var candParent = Path.GetDirectoryName(candFull);
            if (string.IsNullOrEmpty(candParent))
                return false;

            return string.Equals(
                Path.TrimEndingDirectorySeparator(candParent),
                parentFull,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool IsUnderDirectory(string? candidate, string? parent, bool allowEqual = false)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(parent))
            return false;

        if (HasAlternateDataStream(candidate) || HasAlternateDataStream(parent))
            return false;

        try
        {
            var candFull = NormalizeFullPath(candidate);
            var parentFull = NormalizeFullPath(parent);
            if (string.Equals(candFull, parentFull, StringComparison.OrdinalIgnoreCase))
                return allowEqual;

            var prefix = parentFull.EndsWith(Path.DirectorySeparatorChar)
                ? parentFull
                : parentFull + Path.DirectorySeparatorChar;
            return candFull.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Walks existing path ancestors from root to leaf, resolving symbolic links and junctions
    /// with cycle and hop limits. Throws <see cref="IOException"/> on ADS, loops, or unresolved targets.
    /// </summary>
    public static string ResolveFinalPathWithAncestors(string path, int maxHops = DefaultMaxReparseHops)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path cannot be empty.", nameof(path));
        if (maxHops <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxHops));
        if (HasAlternateDataStream(path))
            throw new IOException($"Alternate data stream path is not allowed: '{path}'.");

        var current = NormalizeFullPath(path);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int hop = 0; hop <= maxHops; hop++)
        {
            if (!visited.Add(current))
                throw new IOException($"Reparse point loop detected while resolving '{path}'.");

            var next = ResolveShallowestReparseSegment(current);
            if (next == null)
                return current;

            if (hop == maxHops)
                throw new IOException($"Reparse point resolution exceeded {maxHops} hops for '{path}'.");

            if (HasAlternateDataStream(next))
                throw new IOException($"Reparse point target contains an alternate data stream: '{next}'.");

            current = NormalizeFullPath(next);
        }

        throw new IOException($"Reparse point resolution exceeded {maxHops} hops for '{path}'.");
    }

    private static string? ResolveShallowestReparseSegment(string normalizedPath)
    {
        var chain = new List<(string Probe, string Suffix)>();
        var probe = normalizedPath;
        var suffix = string.Empty;

        while (!string.IsNullOrEmpty(probe))
        {
            var parent = Path.GetDirectoryName(probe);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, StringComparison.OrdinalIgnoreCase))
                break;

            chain.Add((probe, suffix));
            var leaf = Path.GetFileName(probe);
            suffix = string.IsNullOrEmpty(suffix) ? leaf : Path.Combine(leaf, suffix);
            probe = Path.TrimEndingDirectorySeparator(parent);
        }

        // Resolve top-down so relative targets inside an ancestor link follow OS traversal semantics.
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            var resolvedBase = TryResolveSingleReparseTarget(chain[i].Probe);
            if (resolvedBase == null)
                continue;

            return string.IsNullOrEmpty(chain[i].Suffix)
                ? resolvedBase
                : NormalizeFullPath(Path.Combine(resolvedBase, chain[i].Suffix));
        }

        return null;
    }

    private static string? TryResolveSingleReparseTarget(string probe)
    {
        FileAttributes attrs;
        try
        {
            attrs = File.GetAttributes(probe);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        if ((attrs & FileAttributes.ReparsePoint) == 0)
            return null;

        var info = (attrs & FileAttributes.Directory) != 0
            ? (FileSystemInfo)new DirectoryInfo(probe)
            : new FileInfo(probe);

        // Non-link reparse tags (e.g. cloud placeholders) report an empty LinkTarget.
        if (string.IsNullOrEmpty(info.LinkTarget))
            return null;

        var target = info.ResolveLinkTarget(returnFinalTarget: false);
        if (target != null)
            return NormalizeFullPath(target.FullName);

        throw new IOException($"Unable to resolve reparse point target for '{probe}'.");
    }
}
