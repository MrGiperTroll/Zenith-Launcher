using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ZenithLauncher.Models;

/// <summary>Full Modrinth project body returned by GET /v2/project/{id}.</summary>
public class ModrinthFullProject : IDisposable
{
    public static string FormatPlatformName(string? raw) => ModrinthProjectVersion.FormatPlatformName(raw);

    public string Id { get; init; } = "";
    public string Slug { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Body { get; init; } = "";
    public string ProjectType { get; init; } = "";
    public ContentSource Source { get; init; } = ContentSource.Modrinth;
    public string Author { get; init; } = "";
    public string AuthorAvatarUrl { get; init; } = "";
    public long Downloads { get; init; }
    public long Follows { get; init; }
    public string IconUrl { get; init; } = "";
    public DateTime DateModified { get; init; }
    public DateTime DateCreated { get; init; }

    // Links
    public string SourceUrl { get; init; } = "";
    public string IssuesUrl { get; init; } = "";
    public string WikiUrl { get; init; } = "";
    public string DiscordUrl { get; init; } = "";

    // License
    public string LicenseId { get; init; } = "";
    public string LicenseName { get; init; } = "";

    // Compatibility
    public string[] GameVersions { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> GroupedGameVersions => FormatGroupedVersions(GameVersions);
    public string[] Loaders { get; init; } = Array.Empty<string>();
    public string[] Categories { get; init; } = Array.Empty<string>();

    // Client/server side
    public string ClientSide { get; init; } = "client";
    public string ServerSide { get; init; } = "server";

    // Supported environments display
    public string ClientSideDisplay => ClientSide.ToLowerInvariant() switch
    {
        "required" => "Client-side (Required)",
        "optional" => "Client-side (Optional)",
        "unsupported" => "Client-side (Unsupported)",
        _ => "Client-side"
    };

    public string ServerSideDisplay => ServerSide.ToLowerInvariant() switch
    {
        "required" => "Server-side (Required)",
        "optional" => "Server-side (Optional)",
        "unsupported" => "Server-side (Unsupported)",
        _ => "Server-side"
    };

    // Moderators & Gallery
    public List<ModrinthTeamMember> TeamMembers { get; init; } = new();
    public List<ModrinthProjectVersion> Versions { get; set; } = new();
    public List<ModrinthGalleryItem> Gallery { get; init; } = new();

    public string? FeaturedImageUrl =>
        Gallery.FirstOrDefault(g => g.Featured)?.Url ?? Gallery.FirstOrDefault()?.Url;

    public string? HeaderImageUrl
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Body))
            {
                var match = Regex.Match(Body, @"!\[.*?\]\((https?://\S+?\.(?:png|jpg|jpeg|gif|webp|svg))\)");
                if (match.Success) return match.Groups[1].Value;

                var htmlMatch = Regex.Match(Body, @"<img\s+[^>]*?src=[""'](https?://\S+?\.(?:png|jpg|jpeg|gif|webp|svg))[""']", RegexOptions.IgnoreCase);
                if (htmlMatch.Success) return htmlMatch.Groups[1].Value;
            }
            return FeaturedImageUrl;
        }
    }

    private List<Common.Utils.MarkdownBlock>? _cachedDescriptionBlocks;
    private volatile bool _disposed;
    public List<Common.Utils.MarkdownBlock> DescriptionBlocks =>
        _disposed ? new() : (_cachedDescriptionBlocks ??= Common.Utils.MarkdownBlockParser.Parse(Body));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_cachedDescriptionBlocks != null)
        {
            foreach (var b in _cachedDescriptionBlocks)
            {
                b.Dispose();
            }
            _cachedDescriptionBlocks.Clear();
        }
        if (Gallery != null)
        {
            foreach (var g in Gallery)
            {
                g.Dispose();
            }
        }
        if (TeamMembers != null)
        {
            foreach (var m in TeamMembers)
            {
                m.Dispose();
            }
        }
        Versions?.Clear();
    }

    public static List<string> FormatGroupedVersions(IEnumerable<string>? rawVersions)
    {
        if (rawVersions == null) return new();
        var list = rawVersions.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().ToList();
        if (list.Count == 0) return new();

        var branchMap = new Dictionary<string, List<string>>();

        foreach (var v in list)
        {
            var branch = GetVersionBranch(v);
            if (!string.IsNullOrEmpty(branch))
            {
                if (!branchMap.TryGetValue(branch, out var bList))
                {
                    bList = new List<string>();
                    branchMap[branch] = bList;
                }
                bList.Add(v);
            }
        }

        var result = new List<(string Display, double SortKey)>();

        foreach (var kvp in branchMap)
        {
            var branch = kvp.Key;
            var versions = kvp.Value;

            bool hasRelease = versions.Any(v => IsReleaseVersion(v));
            var latestInBranch = versions.OrderByDescending(v => ParseVersionNumber(v)).First();

            string display;
            if (!hasRelease)
            {
                display = latestInBranch;
            }
            else
            {
                if (branch.StartsWith("1.") || versions.Count > 1 || versions.Any(v => v.Count(c => c == '.') >= 2))
                {
                    display = $"{branch}.x";
                }
                else
                {
                    display = branch;
                }
            }

            double sortKey = ParseVersionNumber(display.Replace(".x", ".0"));
            result.Add((display, sortKey));
        }

        return result
            .OrderByDescending(r => r.SortKey)
            .Select(r => r.Display)
            .Distinct()
            .ToList();
    }

    public static string GetVersionBranch(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return "";
        var trimmed = v.Trim();

        var weekMatch = Regex.Match(trimmed, @"^(\d{2})w(\d{2})[a-z]?$", RegexOptions.IgnoreCase);
        if (weekMatch.Success)
        {
            int yy = int.Parse(weekMatch.Groups[1].Value);
            int ww = int.Parse(weekMatch.Groups[2].Value);
            if (yy < 19 || (yy == 19 && ww <= 14)) return "1.14";
            if (yy == 19 && ww <= 46) return "1.15";
            if (yy == 20 && ww <= 30) return "1.16";
            if (yy == 20 || (yy == 21 && ww <= 20)) return "1.17";
            if (yy == 21 || (yy == 22 && ww <= 7)) return "1.18";
            if (yy == 22 && ww <= 19) return "1.19";
            if (yy == 22 || (yy == 23 && ww <= 7)) return "1.20";
            if (yy == 23 || (yy == 24 && ww <= 14)) return "1.21";
            return "1.21";
        }

        var dashIdx = trimmed.IndexOf('-');
        var baseVer = dashIdx > 0 ? trimmed[..dashIdx] : trimmed;

        var parts = baseVer.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            return $"{parts[0]}.{parts[1]}";
        }
        if (parts.Length == 1 && int.TryParse(parts[0], out _))
        {
            return parts[0];
        }

        return trimmed;
    }

    public static bool IsReleaseVersion(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return false;
        var lower = v.ToLowerInvariant();
        if (lower.Contains("snapshot") || lower.Contains("pre") || lower.Contains("rc") ||
            lower.Contains("alpha") || lower.Contains("beta") || lower.Contains("infinite"))
            return false;
        if (Regex.IsMatch(lower, @"^\d{2}w\d{2}")) return false;
        return true;
    }

    public static double ParseVersionNumber(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return 0;
        var digits = new string(v.Where(c => char.IsDigit(c) || c == '.').ToArray());
        var parts = digits.Split('.', StringSplitOptions.RemoveEmptyEntries);
        double result = 0;
        foreach (var p in parts)
        {
            if (int.TryParse(p, out var n))
                result = result * 1000 + n;
        }
        return result;
    }
}
