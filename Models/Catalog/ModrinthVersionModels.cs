using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ZenithLauncher.Services;

namespace ZenithLauncher.Models;

/// <summary>Single version of a Modrinth project returned by GET /v2/project/{id}/version.</summary>
public partial class ModrinthProjectVersion : ObservableObject
{
    public string Id { get; init; } = "";
    public string ProjectId { get; init; } = "";
    public string MavenCoordinates => $"maven.modrinth:{(string.IsNullOrWhiteSpace(ProjectId) ? "project" : ProjectId)}:{Id}";
    public string GradleSnippet =>
$@"repositories {{
    exclusiveContent {{
        forRepository {{
            maven {{
                name = ""Modrinth""
                url = ""https://api.modrinth.com/maven""
            }}
        }}
        // forRepositories(fg.repository) // Uncomment when using ForgeGradle
        filter {{
            includeGroup ""maven.modrinth""
        }}
    }}
}}

// Standard Gradle dependency
dependencies {{
    implementation ""maven.modrinth:{(string.IsNullOrWhiteSpace(ProjectId) ? "project" : ProjectId)}:{Id}""
}}

// Legacy Loom dependency
dependencies {{
    modImplementation ""maven.modrinth:{(string.IsNullOrWhiteSpace(ProjectId) ? "project" : ProjectId)}:{Id}""
}}";
    public string Name { get; init; } = "";
    public string VersionNumber { get; init; } = "";
    public string Changelog { get; init; } = "";
    public string CleanChangelog =>
        string.IsNullOrWhiteSpace(Changelog)
            ? "No changelog provided for this version."
            : Common.Utils.MarkdownSanitizer.Clean(Changelog);
    public bool HasChangelog => !string.IsNullOrWhiteSpace(Changelog);

    public string VersionType { get; init; } = "release"; // release, beta, alpha
    public DateTime DatePublished { get; init; }
    public long Downloads { get; init; } = 0;
    public string AuthorId { get; init; } = "";
    public string AuthorName { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTopTimelineLine))]
    private bool _isFirstInTimeline;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBottomTimelineLine))]
    private bool _isLastInTimeline;

    public bool ShowTopTimelineLine => !IsFirstInTimeline;
    public bool ShowBottomTimelineLine => !IsLastInTimeline;

    public string DownloadsLabel
    {
        get
        {
            if (Downloads >= 1_000_000) return $"{Downloads / 1_000_000.0:0.##}M";
            if (Downloads >= 1_000) return $"{Downloads / 1000.0:0.#}K";
            return Downloads > 0 ? Downloads.ToString() : "—";
        }
    }

    public string[] GameVersions { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> GroupedGameVersions => ModrinthFullProject.FormatGroupedVersions(GameVersions);
    public string[] Loaders { get; init; } = Array.Empty<string>();
    public List<ModrinthVersionFile> Files { get; init; } = new();
    public List<ModrinthDependency> Dependencies { get; init; } = new();
    public string PrimaryFileName =>
        Files.Count > 0 ? Files[0].Filename : "";
    public long PrimaryFileSize =>
        Files.Count > 0 ? Files[0].FileSize : 0;

    public static string FormatPlatformName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim();
        if (s.Equals("all platforms", StringComparison.OrdinalIgnoreCase)) return "All platforms";
        if (s.Equals("babric", StringComparison.OrdinalIgnoreCase)) return "Fabric";
        if (s.Equals("fabric", StringComparison.OrdinalIgnoreCase)) return "Fabric";
        if (s.Equals("forge", StringComparison.OrdinalIgnoreCase)) return "Forge";
        if (s.Equals("neoforge", StringComparison.OrdinalIgnoreCase)) return "NeoForge";
        if (s.Equals("quilt", StringComparison.OrdinalIgnoreCase)) return "Quilt";
        if (s.Equals("liteloader", StringComparison.OrdinalIgnoreCase)) return "LiteLoader";
        if (s.Equals("optifine", StringComparison.OrdinalIgnoreCase)) return "OptiFine";
        if (s.Equals("canvas", StringComparison.OrdinalIgnoreCase)) return "Canvas";
        if (s.Equals("iris", StringComparison.OrdinalIgnoreCase)) return "Iris";
        if (s.Length <= 1) return s.ToUpperInvariant();
        return char.ToUpperInvariant(s[0]) + s.Substring(1);
    }

    public string PrimaryLoader => Loaders.Length > 0 ? FormatPlatformName(Loaders[0]) : "";
    public string PrimaryGameVersion => GameVersions.Length > 0 ? GameVersions[0] : "";

    public string FileSizeLabel
    {
        get
        {
            var s = PrimaryFileSize;
            return s >= 1_048_576 ? $"{s / 1_048_576.0:0.#} MB"
                 : s >= 1024 ? $"{s / 1024.0:0.#} KB"
                 : $"{s} B";
        }
    }

    public string VersionTypeDisplay =>
        VersionType.ToLowerInvariant() switch
        {
            "release" => "Release",
            "beta" => "Beta",
            "alpha" => "Alpha",
            _ => VersionType
        };

    public string VersionTypeInitial =>
        !string.IsNullOrEmpty(VersionType) ? VersionType[..1].ToUpperInvariant() : "R";

    public string GameVersionsLabel => string.Join(", ", GameVersions);
    public string LoadersLabel => string.Join(", ", Loaders);
    public string DateReleaseDisplay =>
        DatePublished == default ? "" : $"on {DatePublished.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
    public string DateLabel =>
        DatePublished == default ? "" : DatePublished.ToString("dd.MM.yyyy");

    public string RelativeTime
    {
        get
        {
            if (DatePublished == default) return "";
            var span = DateTime.UtcNow - DatePublished.ToUniversalTime();
            if (span.TotalDays >= 365)
            {
                int yrs = Math.Max(1, (int)(span.TotalDays / 365));
                return $"{yrs} {(yrs == 1 ? "year" : "years")} ago";
            }
            if (span.TotalDays >= 30)
            {
                int mos = Math.Max(1, (int)(span.TotalDays / 30));
                return $"{mos} {(mos == 1 ? "month" : "months")} ago";
            }
            if (span.TotalDays >= 7)
            {
                int wks = Math.Max(1, (int)(span.TotalDays / 7));
                return $"{wks} {(wks == 1 ? "week" : "weeks")} ago";
            }
            if (span.TotalDays >= 1)
            {
                int days = Math.Max(1, (int)span.TotalDays);
                return $"{days} {(days == 1 ? "day" : "days")} ago";
            }
            return "today";
        }
    }

    private static readonly IBrush ReleaseBrush = new SolidColorBrush(Color.Parse("#10B981"));
    private static readonly IBrush BetaBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush AlphaBrush = new SolidColorBrush(Color.Parse("#EF4444"));

    public IBrush TimelineColorBrush
    {
        get
        {
            var vt = VersionType?.ToLowerInvariant() ?? "";
            var n = Name ?? "";
            if (vt == "alpha" || n.Contains("alpha", StringComparison.OrdinalIgnoreCase)) return AlphaBrush;
            if (vt == "beta" || n.Contains("beta", StringComparison.OrdinalIgnoreCase) || n.Contains("snapshot", StringComparison.OrdinalIgnoreCase) || n.Contains("-rc", StringComparison.OrdinalIgnoreCase) || n.Contains("-pre", StringComparison.OrdinalIgnoreCase)) return BetaBrush;
            return ReleaseBrush;
        }
    }

    public bool HasChangelogLines => ChangelogBulletLines.Count > 0;

    public IReadOnlyList<string> ChangelogBulletLines
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Changelog)) return Array.Empty<string>();
            var rawLines = Changelog.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var result = new List<string>();
            foreach (var r in rawLines)
            {
                var line = r.Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (line.StartsWith("#"))
                {
                    line = line.TrimStart('#').Trim();
                    if (string.IsNullOrWhiteSpace(line)) continue;
                }
                if (line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("+ "))
                {
                    line = line[2..].TrimStart();
                }
                line = Common.Utils.MarkdownSanitizer.Clean(line).Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (!line.StartsWith("\u2022"))
                {
                    line = "\u2022 " + line;
                }
                result.Add(line);
                if (result.Count >= 25) break;
            }
            return result;
        }
    }
}

public class ModrinthVersionFile
{
    public string? Sha256 { get; init; }
    public string? Sha512 { get; init; }
    public string? Sha1 { get; init; }
    public string Url { get; init; } = "";
    public string Filename { get; init; } = "";
    public long FileSize { get; init; } = 0;
    public bool IsPrimary { get; init; }
}
