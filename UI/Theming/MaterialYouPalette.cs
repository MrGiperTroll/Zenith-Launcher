using System;
using Avalonia.Media;
using ZenithLauncher.Models;

namespace ZenithLauncher.UI.Theming;

/// <summary>
/// Derives Material Design 3 tonal-spot color roles from a seed accent color:
/// quiet elevated surface containers, whisper-soft outline-variant dividers,
/// a darker, more saturated primary for the Zenith seed, and Tone-40 primary in Light mode.
/// </summary>
internal readonly record struct MaterialYouTokens(
    Color Accent,
    Color AccentHover,
    Color AccentPressed,
    Color OnAccent,
    Color AccentContainer,
    Color AccentSoft,
    Color Bg,
    Color SidebarBg,
    Color Surface,
    Color Card,
    Color Panel,
    Color Field,
    Color Hover,
    Color BorderDark,
    Color BorderStrong,
    Color BorderCardSoft,
    Color BorderInput,
    Color BorderHover,
    Color BorderSoft,
    Color TextPrimary,
    Color TextSecondary);

internal static class MaterialYouPalette
{
    private const double MinSecondaryContrast = 4.6;
    private const double MinPrimaryButtonContrast = 4.6;

    public static MaterialYouTokens Generate(Color seed, bool isLight)
    {
        var (h, s, _) = ToHsl(seed);
        var isAchromatic = s < 0.06;
        // Material 3 neutral palettes carry very low, refined chroma (~0.05-0.14) so surfaces feel warm/cool, never neon.
        var surfS = isAchromatic ? 0.0 : Math.Clamp(s * 0.14, 0.06, 0.14);
        var outlineS = isAchromatic ? 0.0 : Math.Clamp(s * 0.12, 0.05, 0.12);
        var primaryS = isAchromatic ? 0.0 : Math.Clamp(s, 0.35, 0.82);

        if (isLight)
        {
            var bg = FromHsl(h, surfS * 0.70, 0.976);            // surface (Tone 98)
            var sidebar = FromHsl(h, surfS * 0.95, 0.946);       // surfaceContainerLow (Tone 95)
            var surface = FromHsl(h, surfS * 0.90, 0.942);       // surfaceContainer (Tone 94)
            var card = FromHsl(h, surfS * 0.85, 0.945);          // surfaceContainer (Tone 94)
            var panel = FromHsl(h, surfS * 1.00, 0.922);         // surfaceContainerHigh (Tone 92)
            var field = FromHsl(h, surfS * 0.95, 0.908);         // surfaceContainerHighest (Tone 90)
            var hover = FromHsl(h, surfS * 1.15, 0.880);         // state-layer lift
            var textPrimary = FromHsl(h, surfS * 0.80, 0.110);   // onSurface (Tone 10)
            var textSecondary = EnsureContrast(
                h,
                surfS * 0.65,
                0.310,
                isLight: true,
                MinSecondaryContrast,
                bg, sidebar, surface, card, field, hover);

            // Light-mode M3 Tone 40: darken high-luminance hues (cyan, yellow) so white onPrimary always hits >= 4.6:1.
            var lightPrimaryS = isAchromatic ? 0 : Math.Clamp(primaryS, 0.42, 0.78);
            var accent = isAchromatic
                ? FromHsl(0, 0, 0.25)
                : EnsureContrast(h, lightPrimaryS, 0.44, isLight: true, MinPrimaryButtonContrast, Colors.White);
            var onAccent = Colors.White;
            var (_, resolvedS, resolvedL) = ToHsl(accent);
            var accentHover = FromHsl(h, resolvedS, Math.Max(0.10, resolvedL - 0.05));
            var accentPressed = FromHsl(h, resolvedS, Math.Max(0.08, resolvedL - 0.10));
            var accentContainer = FromHsl(h, isAchromatic ? 0 : Math.Clamp(s * 0.70, 0.30, 0.65), 0.90);
            var accentSoft = FromHsl(h, isAchromatic ? 0 : Math.Clamp(s * 0.50, 0.20, 0.45), 0.92);

            return new MaterialYouTokens(
                Accent: accent,
                AccentHover: accentHover,
                AccentPressed: accentPressed,
                OnAccent: onAccent,
                AccentContainer: accentContainer,
                AccentSoft: accentSoft,
                Bg: bg,
                SidebarBg: sidebar,
                Surface: surface,
                Card: card,
                Panel: panel,
                Field: field,
                Hover: hover,
                // Whisper-soft dividers and edges so containers separate primarily through tonal steps.
                BorderDark: FromHsl(h, outlineS, 0.882),
                BorderStrong: FromHsl(h, outlineS * 1.1, 0.820),
                BorderCardSoft: FromHsl(h, outlineS * 0.9, 0.892),
                BorderInput: FromHsl(h, outlineS * 1.1, 0.815),
                BorderHover: FromHsl(h, outlineS * 1.3, 0.700),
                BorderSoft: FromHsl(h, outlineS * 0.8, 0.902),
                TextPrimary: textPrimary,
                TextSecondary: textSecondary);
        }
        else
        {
            // Keep the dark Zenith preset close to its violet swatch while retaining
            // Material You's tonal spacing and the neutral surfaces of other presets.
            bool zenith = seed == Color.Parse(ZenithTheme.DefaultAccent);
            double shade = zenith ? 0.018 : 0;
            var sidebar = FromHsl(h, surfS * 0.95, 0.055 - shade);
            var bg = FromHsl(h, surfS * 0.95, 0.082 - shade);
            var surface = FromHsl(h, surfS * 1.00, 0.125 - shade);
            var card = FromHsl(h, surfS * 1.00, 0.128 - shade);
            var panel = FromHsl(h, surfS * 1.05, 0.165 - shade);
            var field = FromHsl(h, surfS * 1.05, 0.192 - shade);
            var hover = FromHsl(h, surfS * 1.10, 0.215 - shade);
            var textPrimary = FromHsl(h, surfS * 0.55, 0.912);   // onSurface (Tone 90)
            var textSecondary = EnsureContrast(
                h,
                surfS * 0.65,
                0.760,
                isLight: false,
                MinSecondaryContrast,
                bg, sidebar, surface, card, field, hover);

            var accent = zenith ? FromHsl(h, s * 0.96, 0.697)
                : isAchromatic ? FromHsl(0, 0, 0.86) : FromHsl(h, Math.Clamp(primaryS * 0.90, 0.42, 0.82), 0.815);
            var accentHover = zenith ? FromHsl(h, s * 0.96, 0.737)
                : isAchromatic ? FromHsl(0, 0, 0.92) : FromHsl(h, Math.Clamp(primaryS * 0.92, 0.44, 0.84), 0.870);
            var accentPressed = zenith ? seed
                : isAchromatic ? FromHsl(0, 0, 0.74) : FromHsl(h, Math.Clamp(primaryS * 0.85, 0.40, 0.78), 0.725);
            var onAccent = EnsureContrast(
                h,
                isAchromatic ? 0 : Math.Clamp(s * 0.65, 0.30, 0.62),
                0.20,
                isLight: true,
                MinPrimaryButtonContrast,
                zenith ? accentPressed : accent);
            var accentContainer = FromHsl(h, isAchromatic ? 0 : Math.Clamp(s * 0.52, 0.24, 0.48), zenith ? 0.225 : 0.285);
            var accentSoft = FromHsl(h, isAchromatic ? 0 : Math.Clamp(s * 0.40, 0.18, 0.36), zenith ? 0.185 : 0.235);

            return new MaterialYouTokens(
                Accent: accent,
                AccentHover: accentHover,
                AccentPressed: accentPressed,
                OnAccent: onAccent,
                AccentContainer: accentContainer,
                AccentSoft: accentSoft,
                Bg: bg,
                SidebarBg: sidebar,
                Surface: surface,
                Card: card,
                Panel: panel,
                Field: field,
                Hover: hover,
                // Quiet hairline dividers (+0.032 above card) instead of high-contrast chalk lines.
                BorderDark: FromHsl(h, outlineS, 0.160 - shade),
                BorderStrong: FromHsl(h, outlineS * 1.1, 0.210 - shade),
                BorderCardSoft: FromHsl(h, outlineS * 0.95, 0.168 - shade),
                BorderInput: FromHsl(h, outlineS * 1.05, 0.218 - shade),
                BorderHover: FromHsl(h, outlineS * 1.3, 0.310 - shade),
                BorderSoft: FromHsl(h, outlineS * 0.85, 0.148 - shade),
                TextPrimary: textPrimary,
                TextSecondary: textSecondary);
        }
    }

    public static LauncherConfigData ToConfig(string accentHex, bool isLight)
    {
        var seed = Color.TryParse(accentHex, out var parsed) ? parsed : Color.Parse(ZenithTheme.DefaultAccent);
        var tokens = Generate(seed, isLight);
        return new LauncherConfigData
        {
            AccentColor = accentHex,
            SimpleAccentColor = accentHex,
            ThemeMode = isLight ? "Light" : "Dark",
            MaterialYouEnabled = true,
            BgColor = ZenithTheme.ColorToHex(tokens.Bg),
            SidebarBgColor = ZenithTheme.ColorToHex(tokens.SidebarBg),
            SurfaceColor = ZenithTheme.ColorToHex(tokens.Surface),
            CardColor = ZenithTheme.ColorToHex(tokens.Card),
            PanelColor = ZenithTheme.ColorToHex(tokens.Panel),
            FieldColor = ZenithTheme.ColorToHex(tokens.Field),
            HoverColor = ZenithTheme.ColorToHex(tokens.Hover),
            BorderDarkColor = ZenithTheme.ColorToHex(tokens.BorderDark),
            TextPrimaryColor = ZenithTheme.ColorToHex(tokens.TextPrimary),
            TextSecondaryColor = ZenithTheme.ColorToHex(tokens.TextSecondary)
        };
    }

    private static Color EnsureContrast(double h, double s, double startL, bool isLight, double minRatio, params Color[] backgrounds)
    {
        var l = startL;
        var candidate = FromHsl(h, s, l);
        for (int i = 0; i < 28; i++)
        {
            if (MeetsAll(candidate, minRatio, backgrounds))
                return candidate;
            l = isLight ? Math.Max(0.04, l - 0.025) : Math.Min(0.96, l + 0.025);
            candidate = FromHsl(h, s, l);
        }
        return candidate;
    }

    private static double Contrast(Color a, Color b)
    {
        var la = ZenithTheme.RelativeLuminance(a) + 0.05;
        var lb = ZenithTheme.RelativeLuminance(b) + 0.05;
        return Math.Max(la, lb) / Math.Min(la, lb);
    }

    private static bool MeetsAll(Color fg, double minRatio, Color[] backgrounds)
    {
        for (int i = 0; i < backgrounds.Length; i++)
        {
            if (Contrast(fg, backgrounds[i]) < minRatio)
                return false;
        }
        return true;
    }

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double l = (max + min) / 2.0;

        if (delta < 1e-6)
            return (0.0, 0.0, l);

        double s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);
        double h;
        if (Math.Abs(max - r) < 1e-6)
            h = ((g - b) / delta) + (g < b ? 6.0 : 0.0);
        else if (Math.Abs(max - g) < 1e-6)
            h = ((b - r) / delta) + 2.0;
        else
            h = ((r - g) / delta) + 4.0;

        return (h * 60.0, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);

        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c / 2.0;

        double r, g, b;
        if (h < 60.0) (r, g, b) = (c, x, 0.0);
        else if (h < 120.0) (r, g, b) = (x, c, 0.0);
        else if (h < 180.0) (r, g, b) = (0.0, c, x);
        else if (h < 240.0) (r, g, b) = (0.0, x, c);
        else if (h < 300.0) (r, g, b) = (x, 0.0, c);
        else (r, g, b) = (c, 0.0, x);

        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round((r + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255.0), 0, 255));
    }
}
