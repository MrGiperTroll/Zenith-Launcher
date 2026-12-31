using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using ZenithLauncher.Services;

namespace ZenithLauncher.UI.Theming;

public static class ZenithTheme
{
    public const string DefaultAccent = "#8B5CF6";

    public static string AccentHex { get; private set; } = DefaultAccent;

    public static string CurrentFontStyle { get; private set; } = "Sans";
    public static string? CurrentCustomFontPath { get; private set; }

    /// <summary>Raised after theme colors are applied (carries resolved accent hex).</summary>
    public static event Action<string>? ThemeApplied;

    /// <summary>Raised after the active UI font family changes.</summary>
    public static event Action? FontChanged;

    // Ensures rare scripts (Klingon pIqaD, Runic, CJK, Korean, Thai, Hindi) never render tofu squares
    // regardless of which primary font style the user selects.
    private const string UniversalFontFallback =
        "avares://Zenith Launcher/Assets/Fonts#pIqaD qolqoS, avares://Zenith%20Launcher/Assets/Fonts#pIqaD qolqoS, " +
        "avares://Zenith Launcher/Assets/Fonts#Monocraft, avares://Zenith%20Launcher/Assets/Fonts#Monocraft, " +
        "Microsoft YaHei UI, Yu Gothic UI, Malgun Gothic, Leelawadee UI, Nirmala UI, Segoe UI, Inter, sans-serif";

    public static void ApplyFont(string? fontStyle, string? customFontPath = null)
    {
        if (Application.Current is not { } app) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyFont(fontStyle, customFontPath));
            return;
        }
        CurrentFontStyle = string.IsNullOrWhiteSpace(fontStyle) ? "Sans" : fontStyle;
        CurrentCustomFontPath = customFontPath;
        FontFamily family;
        if (!string.IsNullOrWhiteSpace(customFontPath) && System.IO.File.Exists(customFontPath))
        {
            try
            {
                var fullPath = System.IO.Path.GetFullPath(customFontPath).Replace('\\', '/');
                var fontName = System.IO.Path.GetFileNameWithoutExtension(customFontPath);
                family = new FontFamily($"file:///{fullPath}#{fontName}, {UniversalFontFallback}");
            }
            catch
            {
                family = new FontFamily(UniversalFontFallback);
            }
        }
        else
        {
            if (string.Equals(fontStyle, "Minecraft", StringComparison.OrdinalIgnoreCase))
            {
                family = new FontFamily($"avares://Zenith Launcher/Assets/Fonts#Monocraft, avares://Zenith Launcher/Assets/Fonts#Minecraft, avares://Zenith%20Launcher/Assets/Fonts#Monocraft, avares://Zenith%20Launcher/Assets/Fonts#Minecraft, Monocraft, Minecraft, {UniversalFontFallback}");
            }
            else if (string.Equals(fontStyle, "pIqaD", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(fontStyle, "pIqaD qolqoS", StringComparison.OrdinalIgnoreCase))
            {
                family = new FontFamily($"avares://Zenith Launcher/Assets/Fonts#pIqaD qolqoS, avares://Zenith%20Launcher/Assets/Fonts#pIqaD qolqoS, {UniversalFontFallback}");
            }
            else
            {
                family = fontStyle switch
                {
                    "Serif" => new FontFamily($"Georgia, Cambria, Times New Roman, {UniversalFontFallback}"),
                    "Monospace" => new FontFamily($"Consolas, Cascadia Code, Courier New, {UniversalFontFallback}"),
                    "System Default" or "System" => new FontFamily($"Segoe UI, Inter, {UniversalFontFallback}"),
                    "Sans" or "" or null => new FontFamily($"Segoe UI, Inter, {UniversalFontFallback}"),
                    _ => new FontFamily($"{fontStyle}, {UniversalFontFallback}")
                };
            }
        }
        app.Resources["AppFontFamily"] = family;
        try { FontChanged?.Invoke(); } catch { /* isolate listeners */ }
    }

    /// <summary>Optional hook run before restarting so callers can flush pending state.</summary>
    public static Action? BeforeRestart { get; set; }

    public static void RestartLauncher()
    {
        try
        {
            try { BeforeRestart?.Invoke(); }
            catch (Exception ex) { LauncherLog.Warn($"Pre-restart flush callback failed: {ex.Message}"); }
            try { Services.DiscordPresenceService.Shutdown(); } catch { }
            try { (Application.Current as App)?.PrepareForRestart(); } catch { }
            try { LauncherLog.Flush(); } catch { }
            try { Program.ReleaseSingleInstanceMutexForRestart(); } catch { }

            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath))
                exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;

            if (!string.IsNullOrEmpty(exePath) && System.IO.File.Exists(exePath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"--restart {Environment.ProcessId}",
                    UseShellExecute = true,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(exePath)
                });
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to restart launcher: {ex.Message}");
        }
        finally
        {
            try { LauncherLog.Flush(); } catch { }
            Environment.Exit(0);
        }
    }

    public static void Apply(Models.LauncherConfigData cfg)
    {
        AccentHex = TryParse(cfg.AccentColor) ? cfg.AccentColor! : DefaultAccent;

        if (Application.Current is not { } app) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Apply(cfg));
            return;
        }
        var r = app.Resources;

        ApplyFont(cfg.FontStyle, cfg.CustomFontPath);

        var seedAccent = Color.Parse(AccentHex);
        var useAdvanced = string.Equals(cfg.ThemeSubTab, "Advanced", StringComparison.OrdinalIgnoreCase);
        var materialYou = cfg.MaterialYouEnabled && !useAdvanced;
        var palette = GenerateHarmonizedPalette(AccentHex, cfg.ThemeMode, cfg.MaterialYouEnabled);
        var bg = Color.Parse(useAdvanced && TryParse(cfg.BgColor) ? cfg.BgColor : palette.BgColor);
        // At this luminance black and white have equal contrast against the background.
        var isLight = RelativeLuminance(bg) > 0.179;
        app.RequestedThemeVariant = isLight ? ThemeVariant.Light : ThemeVariant.Dark;
        if (isLight != (palette.ThemeMode == "Light"))
            palette = GenerateHarmonizedPalette(AccentHex, isLight ? "Light" : "Dark", cfg.MaterialYouEnabled);

        var materialTokens = materialYou ? MaterialYouPalette.Generate(seedAccent, isLight) : (MaterialYouTokens?)null;
        var accent = materialTokens?.Accent ?? seedAccent;
        var hover = materialTokens?.AccentHover ?? Lighten(accent, 0.16f);
        var pressed = materialTokens?.AccentPressed ?? Darken(accent, 0.2f);

        // Missing fields in older custom themes deserialize to the dark config defaults.
        var defaults = useAdvanced && isLight ? new Models.LauncherConfigData() : null;
        Color Resolve(string value, string fallback, string? inherited) =>
            useAdvanced && !string.Equals(value, inherited, StringComparison.OrdinalIgnoreCase) && Color.TryParse(value, out var color)
                ? color : Color.Parse(fallback);
        var sidebarBg = Resolve(cfg.SidebarBgColor, palette.SidebarBgColor, defaults?.SidebarBgColor);
        var surface = Resolve(cfg.SurfaceColor, palette.SurfaceColor, defaults?.SurfaceColor);
        var card = Resolve(cfg.CardColor, palette.CardColor, defaults?.CardColor);
        var panel = Resolve(cfg.PanelColor, palette.PanelColor, defaults?.PanelColor);
        var field = Resolve(cfg.FieldColor, palette.FieldColor, defaults?.FieldColor);
        var borderDark = Resolve(cfg.BorderDarkColor, palette.BorderDarkColor, defaults?.BorderDarkColor);
        var hoverTint = Resolve(cfg.HoverColor, palette.HoverColor, defaults?.HoverColor);
        var textPrimary = Resolve(cfg.TextPrimaryColor, palette.TextPrimaryColor, defaults?.TextPrimaryColor);
        var textSecondary = Resolve(cfg.TextSecondaryColor, palette.TextSecondaryColor, defaults?.TextSecondaryColor);

        // Surfaces
        SetBrushColor(r, "BgBrush", bg);
        SetBrushColor(r, "SidebarBgBrush", sidebarBg);
        SetBrushColor(r, "SurfaceBrush", surface);
        SetBrushColor(r, "ContentSurfaceBrush", Blend(surface, bg, 0.4f));
        SetBrushColor(r, "CardBrush", card);
        SetBrushColor(r, "CardAltBrush", Blend(card, surface, 0.45f));
        SetBrushColor(r, "PanelBrush", panel);
        SetBrushColor(r, "PanelBrushTransparent", Color.FromArgb(0, panel.R, panel.G, panel.B));
        SetBrushColor(r, "FieldBrush", field);
        SetBrushColor(r, "InputFocusBrush", Blend(field, bg, 0.35f));
        SetBrushColor(r, "ChipBrush", Blend(card, panel, 0.5f));
        SetBrushColor(r, "IconChipBrush", Blend(card, bg, 0.5f));
        SetBrushColor(r, "LogSidebarBrush", Blend(bg, sidebarBg, 0.5f));

        // Hovers and Tabs
        SetBrushColor(r, "RowHoverBrush", hoverTint);
        SetBrushColor(r, "RowHoverBrushTransparent", Color.FromArgb(0, hoverTint.R, hoverTint.G, hoverTint.B));
        var tabActive = materialTokens?.AccentContainer ?? Blend(accent, sidebarBg, 0.22f);
        SetBrushColor(r, "TabActiveBrush", tabActive);
        SetBrushColor(r, "TabActiveBrushTransparent", Color.FromArgb(0, tabActive.R, tabActive.G, tabActive.B));
        SetBrushColor(r, "TabHoverBrush", materialTokens is { } mt ? Blend(mt.Accent, sidebarBg, 0.12f) : Blend(accent, sidebarBg, 0.14f));
        SetBrushColor(r, "TabPressedBrush", Blend(pressed, sidebarBg, 0.28f));

        // Derive borders from the tonal palette when Material You or Light mode is active.
        var borderStrong = materialTokens?.BorderStrong ?? (isLight ? Blend(textPrimary, borderDark, 0.18f) : Color.Parse("#2E3038"));
        var borderCardSoft = materialTokens?.BorderCardSoft ?? (isLight ? Blend(borderDark, card, 0.8f) : Color.Parse("#26282E"));
        var borderInput = materialTokens?.BorderInput ?? (isLight ? Blend(textPrimary, borderDark, 0.1f) : Color.Parse("#282A30"));
        var borderHover = materialTokens?.BorderHover ?? (isLight ? Blend(textPrimary, borderDark, 0.35f) : Color.Parse("#3A3D46"));
        var borderSoft = materialTokens?.BorderSoft ?? (isLight ? Blend(borderDark, bg, 0.6f) : Color.Parse("#222428"));

        SetBrushColor(r, "BorderDarkBrush", borderDark);
        SetBrushColor(r, "BorderStrongBrush", borderStrong);
        SetBrushColor(r, "BorderCardSoftBrush", borderCardSoft);
        SetBrushColor(r, "BorderInputBrush", borderInput);
        SetBrushColor(r, "BorderHoverBrush", borderHover);
        SetBrushColor(r, "BorderEditorBrush", borderInput);
        SetBrushColor(r, "BorderIconBrush", borderCardSoft);
        SetBrushColor(r, "BorderSoftBrush", borderSoft);

        // The shared ComboBox popup uses these Fluent resource keys rather
        // than the trigger's CardBrush. Keep the popup in the live palette as
        // well (in particular, dark default brushes are unreadable in Light).
        SetBrushColor(r, "ComboBoxDropDownBackground", card);
        SetBrushColor(r, "ComboBoxDropDownBorderBrush", borderCardSoft);
        SetBrushColor(r, "ComboBoxDropDownBorderBrushPointerOver", borderHover);

        // Accents
        var luminance = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255.0;
        var onAccent = materialTokens?.OnAccent ?? (luminance > 0.65 ? Color.Parse("#131416") : Colors.White);

        SetBrushColor(r, "AccentBrush", accent);
        SetBrushColor(r, "AccentBrushHover", hover);
        SetBrushColor(r, "AccentPressed", pressed);
        SetBrushColor(r, "OnAccentBrush", onAccent);
        SetBrushColor(r, "AccentSoftBrush", materialTokens?.AccentSoft ?? Blend(accent, bg, 0.22f));
        SetBrushColor(r, "AccentDimBrush", materialTokens?.AccentContainer ?? Blend(accent, bg, 0.12f));
        SetBrushColor(r, "AccentBorderBrush", Blend(accent, borderDark, 0.55f));
        SetBrushColor(r, "AccentTranslucentBrush", Color.FromArgb(0x22, accent.R, accent.G, accent.B));

        // Overlays
        SetBrushColor(r, "OverlayBrush", Color.FromArgb(205, bg.R, bg.G, bg.B));

        // Shadows (harmonized with theme luminance)
        var shadowBase = isLight ? Color.FromRgb(15, 23, 42) : Colors.Black;
        r["PopupBoxShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 10, Blur = 32, Spread = 0, Color = Color.FromArgb(isLight ? (byte)0x30 : (byte)0x50, shadowBase.R, shadowBase.G, shadowBase.B) });
        r["SubmenuBoxShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 10, Blur = 28, Spread = 0, Color = Color.FromArgb(isLight ? (byte)0x2E : (byte)0x50, shadowBase.R, shadowBase.G, shadowBase.B) });
        r["ModalBoxShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 18, Blur = 46, Spread = 0, Color = Color.FromArgb(isLight ? (byte)0x38 : (byte)0x55, shadowBase.R, shadowBase.G, shadowBase.B) });
        r["ToastBoxShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 4, Blur = 16, Spread = 0, Color = Color.FromArgb(isLight ? (byte)0x28 : (byte)0x40, shadowBase.R, shadowBase.G, shadowBase.B) });

        // Text
        SetBrushColor(r, "TextPrimaryBrush", textPrimary);
        SetBrushColor(r, "TextSecondaryBrush", textSecondary);
        SetBrushColor(r, "TextSoftBrush", Blend(textPrimary, textSecondary, 0.5f));
        SetBrushColor(r, "TextLabelBrush", Blend(textSecondary, bg, 0.8f));
        SetBrushColor(r, "TextMutedBrush", Blend(textSecondary, bg, 0.65f));
        SetBrushColor(r, "TextSubtleBrush", Blend(textSecondary, bg, 0.55f));
        SetBrushColor(r, "TextFaintBrush", Blend(textSecondary, bg, 0.45f));
        SetBrushColor(r, "TextPlaceholderBrush", Blend(textSecondary, bg, 0.40f));
        SetBrushColor(r, "TextCaptionBrush", Blend(textSecondary, bg, 0.30f));
        SetBrushColor(r, "TextDisabledBrush", Blend(textSecondary, bg, 0.35f));

        // Text selection dynamic highlights
        r["TextControlSelectionHighlightColor"] = accent;
        SetBrushColor(r, "TextSelectionBackground", accent);
        SetBrushColor(r, "TextControlSelectionHighlightBrush", accent);
        SetBrushColor(r, "TextControlSelectionHighlightColorBrush", accent);
        SetBrushColor(r, "TextSelectionHighlightColor", accent);
        SetBrushColor(r, "TextControlBorderBrushFocused", accent);
        SetBrushColor(r, "TextControlBackgroundFocused", field);
        SetBrushColor(r, "TextControlBackgroundPointerOver", surface);
        SetBrushColor(r, "TextControlBorderBrushPointerOver", Blend(accent, borderDark, 0.55f));

        // Slider dynamic brush overrides (filled = accent, unfilled = subtle, thumb = white)
        Color ControlStroke(float amount) => isLight ? Darken(borderDark, amount) : Lighten(borderDark, amount);
        SetBrushColor(r, "SliderTrackFill", ControlStroke(0.10f));
        SetBrushColor(r, "SliderTrackFillPointerOver", ControlStroke(0.18f));
        SetBrushColor(r, "SliderTrackFillPressed", ControlStroke(0.10f));
        SetBrushColor(r, "SliderTrackValueFill", accent);
        SetBrushColor(r, "SliderTrackValueFillPointerOver", hover);
        SetBrushColor(r, "SliderTrackValueFillPressed", pressed);
        var activeKnob = materialTokens?.OnAccent ?? Colors.White;
        var sliderThumb = materialTokens?.Accent ?? (isLight ? accent : Colors.White);
        SetBrushColor(r, "SliderThumbBackground", sliderThumb);
        SetBrushColor(r, "SliderThumbBackgroundPointerOver", materialTokens?.AccentHover ?? (isLight ? hover : Colors.White));
        SetBrushColor(r, "SliderThumbBackgroundPressed", materialTokens?.AccentPressed ?? (isLight ? pressed : Colors.White));

        // CheckBox dynamic overrides (follow surfaces + accent)
        SetBrushColor(r, "CheckBoxCheckBackgroundFillUnchecked", field);
        SetBrushColor(r, "CheckBoxCheckBackgroundStrokeUnchecked", ControlStroke(0.20f));
        SetBrushColor(r, "CheckBoxCheckBackgroundFillUncheckedPointerOver", field);
        SetBrushColor(r, "CheckBoxCheckBackgroundStrokeUncheckedPointerOver", accent);
        SetBrushColor(r, "CheckBoxCheckBackgroundFillUncheckedPressed", field);
        SetBrushColor(r, "CheckBoxCheckBackgroundStrokeUncheckedPressed", accent);
        SetBrushColor(r, "CheckBoxCheckBackgroundFillChecked", accent);
        SetBrushColor(r, "CheckBoxCheckBackgroundFillCheckedPointerOver", hover);
        SetBrushColor(r, "CheckBoxCheckBackgroundFillCheckedPressed", accent);
        SetBrushColor(r, "CheckBoxCheckGlyphForegroundChecked", onAccent);
        SetBrushColor(r, "CheckBoxCheckGlyphForegroundCheckedPointerOver", onAccent);
        SetBrushColor(r, "CheckBoxCheckGlyphForegroundCheckedPressed", onAccent);

        // Expander overrides
        SetBrushColor(r, "ExpanderBorderBrush", borderCardSoft);
        SetBrushColor(r, "ExpanderBorderBrushPointerOver", borderCardSoft);
        SetBrushColor(r, "ExpanderBorderBrushPressed", borderCardSoft);
        SetBrushColor(r, "ExpanderHeaderBackground", field);
        SetBrushColor(r, "ExpanderHeaderBackgroundPointerOver", hoverTint);
        SetBrushColor(r, "ExpanderHeaderBackgroundPressed", field);
        SetBrushColor(r, "ExpanderHeaderBorderBrushPointerOver", Colors.Transparent);
        SetBrushColor(r, "ExpanderHeaderBorderBrushPressed", Colors.Transparent);
        SetBrushColor(r, "ExpanderBackground", field);
        SetBrushColor(r, "ExpanderBackgroundPointerOver", field);
        SetBrushColor(r, "ExpanderBackgroundPressed", field);

        // ToggleSwitch dynamic overrides (follow surfaces + accent, white knobs)
        SetBrushColor(r, "ToggleSwitchFillOff", field);
        SetBrushColor(r, "ToggleSwitchStrokeOff", ControlStroke(0.20f));
        SetBrushColor(r, "ToggleSwitchFillOffPointerOver", field);
        SetBrushColor(r, "ToggleSwitchStrokeOffPointerOver", accent);
        SetBrushColor(r, "ToggleSwitchFillOn", accent);
        SetBrushColor(r, "ToggleSwitchStrokeOn", accent);
        SetBrushColor(r, "ToggleSwitchFillOnPointerOver", hover);
        SetBrushColor(r, "ToggleSwitchStrokeOnPointerOver", hover);
        SetBrushColor(r, "ToggleSwitchKnobFillOff", textPrimary);
        SetBrushColor(r, "ToggleSwitchKnobFillOffPointerOver", textPrimary);
        SetBrushColor(r, "ToggleSwitchKnobFillOn", activeKnob);
        SetBrushColor(r, "ToggleSwitchKnobFillOnPointerOver", activeKnob);

        // Menu / ContextMenu / Submenu dynamic overrides
        var cardAlt = Blend(card, surface, 0.45f);
        var menuPressed = Blend(accent, surface, 0.18f);
        SetBrushColor(r, "MenuFlyoutPresenterBackground", cardAlt);
        SetBrushColor(r, "MenuFlyoutPresenterBorderBrush", borderStrong);
        SetBrushColor(r, "MenuFlyoutItemBackgroundPointerOver", hoverTint);
        SetBrushColor(r, "MenuFlyoutItemBackgroundPressed", menuPressed);
        SetBrushColor(r, "MenuFlyoutSubItemBackgroundPointerOver", hoverTint);
        SetBrushColor(r, "MenuFlyoutSubItemBackgroundPressed", menuPressed);
        SetBrushColor(r, "MenuFlyoutItemForeground", textPrimary);
        SetBrushColor(r, "MenuFlyoutItemForegroundPointerOver", textPrimary);
        SetBrushColor(r, "MenuFlyoutItemForegroundPressed", textPrimary);
        SetBrushColor(r, "MenuFlyoutSubItemChevron", textSecondary);
        SetBrushColor(r, "MenuFlyoutSubItemChevronPointerOver", textPrimary);

        // Gradients
        r["AccentGradientStart"] = hover;
        r["AccentGradientMid"] = accent;
        r["AccentGradientEnd"] = pressed;

        // Subtle logo dynamic gradient - replace resource entry so DynamicResource bindings refresh immediately
        r["SubtleEmeraldBrush"] = new ImmutableLinearGradientBrush(
            new[]
            {
                new ImmutableGradientStop(0, hover),
                new ImmutableGradientStop(1, pressed)
            },
            opacity: 1,
            startPoint: new RelativePoint(0, 0, RelativeUnit.Relative),
            endPoint: new RelativePoint(1, 1, RelativeUnit.Relative));

        try { ThemeApplied?.Invoke(AccentHex); } catch { /* isolate listeners */ }
    }

    private static void SetBrushColor(Avalonia.Controls.IResourceDictionary r, string key, Color color)
    {
        r[key] = new ImmutableSolidColorBrush(color);
    }

    private static bool TryParse(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try { Color.Parse(hex); return true; }
        catch { return false; }
    }

    internal static double RelativeLuminance(Color color)
    {
        static double Linear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(color.R / 255d) + 0.7152 * Linear(color.G / 255d) + 0.0722 * Linear(color.B / 255d);
    }

    private static Color Lighten(Color c, float amount)
        => Color.FromRgb(
            (byte)Math.Clamp(c.R + (255 - c.R) * amount, 0, 255),
            (byte)Math.Clamp(c.G + (255 - c.G) * amount, 0, 255),
            (byte)Math.Clamp(c.B + (255 - c.B) * amount, 0, 255));

    private static Color Darken(Color c, float amount)
        => Color.FromRgb(
            (byte)Math.Clamp(c.R * (1 - amount), 0, 255),
            (byte)Math.Clamp(c.G * (1 - amount), 0, 255),
            (byte)Math.Clamp(c.B * (1 - amount), 0, 255));

    private static Color Blend(Color fg, Color bg, float alpha)
        => Color.FromRgb(
            (byte)(fg.R * alpha + bg.R * (1 - alpha)),
            (byte)(fg.G * alpha + bg.G * (1 - alpha)),
            (byte)(fg.B * alpha + bg.B * (1 - alpha)));

    public static Models.LauncherConfigData GenerateHarmonizedPalette(string accentHex, string themeMode = "Dark", bool materialYou = false)
    {
        if (!TryParse(accentHex)) accentHex = DefaultAccent;

        var light = string.Equals(themeMode, "Light", StringComparison.OrdinalIgnoreCase);
        if (materialYou)
            return MaterialYouPalette.ToConfig(accentHex, light);

        return new Models.LauncherConfigData
        {
            AccentColor = accentHex,
            SimpleAccentColor = accentHex,
            ThemeMode = light ? "Light" : "Dark",
            BgColor = light ? "#F5F6F8" : "#131416",
            SidebarBgColor = light ? "#ECEEF2" : "#101113",
            SurfaceColor = light ? "#FFFFFF" : "#18191C",
            CardColor = light ? "#FFFFFF" : "#18191C",
            PanelColor = light ? "#F0F2F5" : "#181A1E",
            FieldColor = light ? "#FAFBFC" : "#1B1C20",
            HoverColor = light ? "#E5E8EE" : "#222429",
            BorderDarkColor = light ? "#D4D8E0" : "#202227",
            TextPrimaryColor = light ? "#191B21" : "#FFFFFF",
            TextSecondaryColor = light ? "#505763" : "#A6ABB6"
        };
    }

    public static string ColorToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static readonly ThemePreset[] Presets =
    {
        new("zenith", "Zenith", "Zenith", "#8B5CF6"),
        new("cobalt", "Cobalt", "Кобальт", "#3B82F6"),
        new("mint", "Mint", "Мята", "#06B6D4"),
        new("bee", "Bee", "Пчела", "#EAB308"),
        new("parchment", "Parchment", "Пергамент", "#FB923C"),
        new("crimson", "Crimson", "Багрянец", "#E11D48"),
        new("rose", "Rose", "Роза", "#EC4899")
    };
}

public class ThemePreset
{
    public string Id { get; }
    public string NameEn { get; }
    public string NameRu { get; }
    public string HexColor { get; }
    public IBrush ColorBrush { get; }
    public bool IsCustomPicker { get; }
    public string DisplayName => L10n.CurrentLanguage == "ru" ? NameRu : NameEn;

    public ThemePreset(string id, string nameEn, string nameRu, string hexColor, bool isCustomPicker = false)
    {
        Id = id;
        NameEn = nameEn;
        NameRu = nameRu;
        HexColor = hexColor;
        IsCustomPicker = isCustomPicker;
        ColorBrush = isCustomPicker ? Brushes.Transparent : new ImmutableSolidColorBrush(Color.Parse(hexColor));
    }
}
