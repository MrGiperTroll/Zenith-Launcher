using System;
using System.Collections.Generic;
using Avalonia.Media;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Services.Localization;

/// <summary>
/// Checks whether the currently active primary UI font contains glyphs for a language's sample characters.
/// Evaluates the primary typeface directly (without OS font fallback) so missing scripts appear dimmed.
/// </summary>
public static class FontSupportChecker
{
    public readonly record struct FontCheckResult(bool IsSupported, string FontDisplayName, string MissingPreview);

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
            return "Minecraft";
        if (string.Equals(style, "Serif", StringComparison.OrdinalIgnoreCase))
            return "Georgia";
        if (string.Equals(style, "Monospace", StringComparison.OrdinalIgnoreCase))
            return "Consolas";
        if (string.Equals(style, "System Default", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(style, "System", StringComparison.OrdinalIgnoreCase))
            return ResolveDefaultFamilyName();

        return "Segoe UI";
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

    public static bool IsSupportedByActiveFont(string? sampleChars) => CheckSupport(sampleChars).IsSupported;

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

        string[] candidates = style switch
        {
            var s when string.Equals(s, "Minecraft", StringComparison.OrdinalIgnoreCase) =>
            [
                "avares://Zenith Launcher/Assets/Fonts#Monocraft",
                "avares://Zenith%20Launcher/Assets/Fonts#Monocraft",
                "avares://Zenith Launcher/Assets/Fonts#Minecraft",
                "avares://Zenith%20Launcher/Assets/Fonts#Minecraft",
                "Monocraft",
                "Minecraft"
            ],
            var s when string.Equals(s, "Serif", StringComparison.OrdinalIgnoreCase) =>
                ["Georgia", "Cambria", "Times New Roman"],
            var s when string.Equals(s, "Monospace", StringComparison.OrdinalIgnoreCase) =>
                ["Consolas", "Cascadia Code", "Courier New"],
            var s when string.Equals(s, "System Default", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(s, "System", StringComparison.OrdinalIgnoreCase) =>
                [],
            _ => ["Segoe UI", "Inter"],
        };

        try
        {
            var fm = FontManager.Current;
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

    private static string ExtractSimpleName(string familySpec)
    {
        var hashIdx = familySpec.IndexOf('#');
        if (hashIdx >= 0 && hashIdx < familySpec.Length - 1)
            return familySpec[(hashIdx + 1)..].Trim('\'', '"', ' ');
        return familySpec.Trim('\'', '"', ' ');
    }
}
