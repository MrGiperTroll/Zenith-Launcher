using System;
using Avalonia.Media;
using ZenithLauncher.Models;

namespace ZenithLauncher.UI.Theming;

/// <summary>
/// Derives Material 3 style tonal surface, border, and text tokens from a single seed accent color
/// while keeping surface chroma restrained and enforcing WCAG AA text contrast across all elevations.
/// </summary>
internal readonly record struct MaterialYouTokens(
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

    public static MaterialYouTokens Generate(Color seed, bool isLight)
    {
        var (h, s, _) = ToHsl(seed);
        // Near-achromatic seeds (white/grey) stay cleanly neutral instead of picking arbitrary hue noise.
        var chroma = s < 0.06 ? 0.0 : Math.Clamp(s, 0.25, 1.0);

        if (isLight)
        {
            var bg = FromHsl(h, chroma * 0.26, 0.968);
            var sidebar = FromHsl(h, chroma * 0.28, 0.928);
            var surface = FromHsl(h, chroma * 0.22, 0.985);
            var card = FromHsl(h, chroma * 0.22, 0.988);
            var panel = FromHsl(h, chroma * 0.27, 0.940);
            var field = FromHsl(h, chroma * 0.24, 0.955);
            var hover = FromHsl(h, chroma * 0.30, 0.892);
            var textPrimary = FromHsl(h, Math.Min(chroma * 0.20, 0.18), 0.105);
            var textSecondary = EnsureContrast(
                h,
                Math.Min(chroma * 0.16, 0.14),
                0.310,
                isLight: true,
                MinSecondaryContrast,
                bg, sidebar, surface, card, field, hover);

            return new MaterialYouTokens(
                Bg: bg,
                SidebarBg: sidebar,
                Surface: surface,
                Card: card,
                Panel: panel,
                Field: field,
                Hover: hover,
                BorderDark: FromHsl(h, chroma * 0.20, 0.815),
                BorderStrong: FromHsl(h, chroma * 0.22, 0.710),
                BorderCardSoft: FromHsl(h, chroma * 0.18, 0.855),
                BorderInput: FromHsl(h, chroma * 0.20, 0.775),
                BorderHover: FromHsl(h, chroma * 0.26, 0.620),
                BorderSoft: FromHsl(h, chroma * 0.16, 0.875),
                TextPrimary: textPrimary,
                TextSecondary: textSecondary);
        }
        else
        {
            var bg = FromHsl(h, chroma * 0.22, 0.080);
            var sidebar = FromHsl(h, chroma * 0.24, 0.055);
            var surface = FromHsl(h, chroma * 0.23, 0.112);
            var card = FromHsl(h, chroma * 0.23, 0.118);
            var panel = FromHsl(h, chroma * 0.24, 0.136);
            var field = FromHsl(h, chroma * 0.25, 0.150);
            var hover = FromHsl(h, chroma * 0.26, 0.185);
            var textPrimary = FromHsl(h, Math.Min(chroma * 0.16, 0.14), 0.945);
            var textSecondary = EnsureContrast(
                h,
                Math.Min(chroma * 0.14, 0.12),
                0.720,
                isLight: false,
                MinSecondaryContrast,
                bg, sidebar, surface, card, field, hover);

            return new MaterialYouTokens(
                Bg: bg,
                SidebarBg: sidebar,
                Surface: surface,
                Card: card,
                Panel: panel,
                Field: field,
                Hover: hover,
                BorderDark: FromHsl(h, chroma * 0.19, 0.215),
                BorderStrong: FromHsl(h, chroma * 0.20, 0.285),
                BorderCardSoft: FromHsl(h, chroma * 0.18, 0.245),
                BorderInput: FromHsl(h, chroma * 0.19, 0.260),
                BorderHover: FromHsl(h, chroma * 0.24, 0.360),
                BorderSoft: FromHsl(h, chroma * 0.16, 0.175),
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
        for (int i = 0; i < 24; i++)
        {
            if (MeetsAll(candidate, minRatio, backgrounds))
                return candidate;
            l = isLight ? Math.Max(0.05, l - 0.025) : Math.Min(0.96, l + 0.025);
            candidate = FromHsl(h, s, l);
        }
        return candidate;
    }

    private static bool MeetsAll(Color fg, double minRatio, Color[] backgrounds)
    {
        var fgLum = ZenithTheme.RelativeLuminance(fg) + 0.05;
        for (int i = 0; i < backgrounds.Length; i++)
        {
            var bgLum = ZenithTheme.RelativeLuminance(backgrounds[i]) + 0.05;
            var ratio = fgLum >= bgLum ? fgLum / bgLum : bgLum / fgLum;
            if (ratio < minRatio)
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
