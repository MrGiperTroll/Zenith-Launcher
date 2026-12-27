using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Services.Localization;

/// <summary>
/// Checks whether the currently active primary UI font contains glyphs for a language's sample characters,
/// and finds a compatible built-in or installed system font when automatic font switching is needed.
/// Evaluates the primary typeface directly (without OS font fallback) so missing scripts appear dimmed.
/// </summary>
public static class FontSupportChecker
{
    public readonly record struct FontCheckResult(bool IsSupported, string FontDisplayName, string MissingPreview);
    public readonly record struct SupportedFontMatch(string FontStyle, string DisplayName);

    private static readonly (string Style, string[] Candidates)[] BuiltInCandidates =
    [
        ("Sans", ["Segoe UI", "Inter"]),
        ("Minecraft",
        [
            "avares://Zenith Launcher/Assets/Fonts#Monocraft",
            "avares://Zenith%20Launcher/Assets/Fonts#Monocraft",
            "avares://Zenith Launcher/Assets/Fonts#Minecraft",
            "avares://Zenith%20Launcher/Assets/Fonts#Minecraft",
            "Monocraft",
            "Minecraft"
        ]),
        ("Serif", ["Georgia", "Cambria", "Times New Roman"]),
        ("Monospace", ["Consolas", "Cascadia Code", "Courier New"]),
        ("pIqaD",
        [
            "avares://Zenith Launcher/Assets/Fonts#pIqaD qolqoS",
            "avares://Zenith%20Launcher/Assets/Fonts#pIqaD qolqoS",
            "pIqaD qolqoS"
        ]),
    ];

    private static readonly string[] PreferredSystemFonts =
    [
        "Segoe UI",
        "Microsoft YaHei UI",
        "Microsoft YaHei",
        "Yu Gothic UI",
        "Meiryo",
        "Malgun Gothic",
        "Nirmala UI",
        "Leelawadee UI",
        "Ebrima",
        "Segoe UI Symbol",
        "Arial Unicode MS",
        "Noto Sans",
    ];

    private static readonly Dictionary<string, SupportedFontMatch?> MatchCache = new(StringComparer.Ordinal);

    public static void ClearCache() => MatchCache.Clear();

    public static string GetActiveFontDisplayName()
    {
        var style = ZenithTheme.CurrentFontStyle;
        var customPath = ZenithTheme.CurrentCustomFontPath;
        if (string.Equals(style, "Custom...", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(customPath))
        {
            return System.IO.Path.GetFileNameWithoutExtension(customPath);
        }

        if (string.Equals(style, "Minecraft", StringComparison.OrdinalIgnoreCase))
            return "Monocraft";
        if (string.Equals(style, "Serif", StringComparison.OrdinalIgnoreCase))
            return "Georgia";
        if (string.Equals(style, "Monospace", StringComparison.OrdinalIgnoreCase))
            return "Consolas";
        if (string.Equals(style, "pIqaD", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(style, "pIqaD qolqoS", StringComparison.OrdinalIgnoreCase))
            return "pIqaD qolqoS";
        if (string.Equals(style, "System Default", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(style, "System", StringComparison.OrdinalIgnoreCase))
            return ResolveDefaultFamilyName();
        if (string.Equals(style, "Sans", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(style))
            return "Segoe UI";

        return style;
    }

    public static FontCheckResult CheckSupport(string? sampleChars)
    {
        var displayName = GetActiveFontDisplayName();
        if (string.IsNullOrEmpty(sampleChars))
            return new FontCheckResult(true, displayName, string.Empty);

        var typeface = TryResolveActiveGlyphTypeface(out var resolvedName);
        if (!string.IsNullOrWhiteSpace(resolvedName))
            displayName = resolvedName;

        if (typeface == null)
            return new FontCheckResult(true, displayName, string.Empty);

        return EvaluateTypeface(typeface, displayName, sampleChars);
    }

    public static bool IsSupportedByActiveFont(string? sampleChars) => CheckSupport(sampleChars).IsSupported;

    /// <summary>
    /// Finds a built-in preset or installed system font that covers both <paramref name="sampleChars"/>
    /// and <paramref name="nativeName"/>. Returns null when no installed font supports the script (e.g. pIqaD).
    /// </summary>
    public static SupportedFontMatch? FindSupportedFont(string? sampleChars, string? nativeName = null)
    {
        var required = string.Concat(sampleChars ?? string.Empty, nativeName ?? string.Empty);
        if (string.IsNullOrEmpty(required))
            return null;

        if (MatchCache.TryGetValue(required, out var cached))
            return cached;

        SupportedFontMatch? result = null;
        try
        {
            var fm = FontManager.Current;

            foreach (var (style, candidates) in BuiltInCandidates)
            {
                var gt = TryResolveCandidate(fm, candidates, out var name);
                if (gt != null && CoversAll(gt, required))
                {
                    result = new SupportedFontMatch(style, name ?? style);
                    break;
                }
            }

            if (result == null)
            {
                foreach (var familyName in PreferredSystemFonts)
                {
                    var gt = TryResolveCandidate(fm, [familyName], out var name);
                    if (gt != null && CoversAll(gt, required))
                    {
                        result = new SupportedFontMatch(name ?? familyName, name ?? familyName);
                        break;
                    }
                }
            }

            if (result == null)
            {
                foreach (var family in fm.SystemFonts)
                {
                    if (PreferredSystemFonts.Contains(family.Name, StringComparer.OrdinalIgnoreCase))
                        continue;

                    if (fm.TryGetGlyphTypeface(new Typeface(family), out var gt) &&
                        gt.FamilyName.Contains(family.Name, StringComparison.OrdinalIgnoreCase) &&
                        CoversAll(gt, required))
                    {
                        result = new SupportedFontMatch(gt.FamilyName, gt.FamilyName);
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[FontSupport] Failed searching supported font: {ex.Message}");
        }

        MatchCache[required] = result;
        return result;
    }

    private static FontCheckResult EvaluateTypeface(GlyphTypeface typeface, string displayName, string sampleChars)
    {
        var cmap = typeface.CharacterToGlyphMap;
        var missing = new List<char>(4);
        bool allSupported = true;

        foreach (var rune in sampleChars.EnumerateRunes())
        {
            if (rune.Value is 0x20 or 0xA0)
                continue;

            if (!cmap.ContainsGlyph(rune.Value))
            {
                allSupported = false;
                if (missing.Count < 4)
                {
                    var text = rune.ToString();
                    foreach (var c in text)
                        missing.Add(c);
                }
            }
        }

        return new FontCheckResult(allSupported, displayName, missing.Count > 0 ? new string(missing.ToArray()) : string.Empty);
    }

    private static bool CoversAll(GlyphTypeface typeface, string text)
    {
        var cmap = typeface.CharacterToGlyphMap;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is 0x20 or 0xA0)
                continue;
            if (!cmap.ContainsGlyph(rune.Value))
                return false;
        }
        return true;
    }

    private static string ResolveDefaultFamilyName()
    {
        try
        {
            var name = FontManager.Current.DefaultFontFamily.Name;
            return string.IsNullOrWhiteSpace(name) ? "System" : name;
        }
        catch
        {
            return "System";
        }
    }

    private static GlyphTypeface? TryResolveActiveGlyphTypeface(out string? resolvedName)
    {
        resolvedName = null;
        var style = ZenithTheme.CurrentFontStyle;
        var customPath = ZenithTheme.CurrentCustomFontPath;

        if (string.Equals(style, "Custom...", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(customPath) &&
            System.IO.File.Exists(customPath))
        {
            try
            {
                var fullPath = System.IO.Path.GetFullPath(customPath).Replace('\\', '/');
                var fontName = System.IO.Path.GetFileNameWithoutExtension(customPath);
                var family = new FontFamily($"file:///{fullPath}#{fontName}");
                if (FontManager.Current.TryGetGlyphTypeface(new Typeface(family), out var customGt))
                {
                    resolvedName = string.IsNullOrWhiteSpace(customGt.FamilyName) ? fontName : customGt.FamilyName;
                    return customGt;
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[FontSupport] Failed to inspect custom font '{customPath}': {ex.Message}");
            }
        }

        var preset = BuiltInCandidates.FirstOrDefault(p => string.Equals(p.Style, style, StringComparison.OrdinalIgnoreCase));
        string[] candidates;
        if (preset.Candidates != null)
        {
            candidates = preset.Candidates;
        }
        else if (string.Equals(style, "System Default", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(style, "System", StringComparison.OrdinalIgnoreCase))
        {
            candidates = [];
        }
        else if (!string.IsNullOrWhiteSpace(style))
        {
            candidates = [style];
        }
        else
        {
            candidates = ["Segoe UI", "Inter"];
        }

        try
        {
            var fm = FontManager.Current;
            var match = TryResolveCandidate(fm, candidates, out resolvedName);
            if (match != null)
                return match;

            if (fm.TryGetGlyphTypeface(new Typeface(fm.DefaultFontFamily), out var defaultGt))
            {
                resolvedName = defaultGt.FamilyName;
                return defaultGt;
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[FontSupport] Failed to resolve active glyph typeface: {ex.Message}");
        }

        return null;
    }

    private static GlyphTypeface? TryResolveCandidate(FontManager fm, string[] candidates, out string? resolvedName)
    {
        resolvedName = null;
        foreach (var candidate in candidates)
        {
            var family = new FontFamily(candidate);
            if (!fm.TryGetGlyphTypeface(new Typeface(family), out var gt))
                continue;

            var expectedSimple = ExtractSimpleName(candidate);
            if (!string.IsNullOrEmpty(expectedSimple) &&
                gt.FamilyName.Contains(expectedSimple, StringComparison.OrdinalIgnoreCase))
            {
                resolvedName = gt.FamilyName;
                return gt;
            }
        }
        return null;
    }

    private static string ExtractSimpleName(string familySpec)
    {
        var hashIdx = familySpec.IndexOf('#');
        if (hashIdx >= 0 && hashIdx < familySpec.Length - 1)
            return familySpec[(hashIdx + 1)..].Trim('\'', '"', ' ');
        return familySpec.Trim('\'', '"', ' ');
    }
}
