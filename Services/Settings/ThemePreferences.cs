using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Services.Settings;

internal sealed class ThemePreferences
{
    private CancellationTokenSource? _customSaveDebounceCts;

    public static bool HasFont(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    public static string CustomAccent(LauncherConfigData cfg) =>
        !string.IsNullOrWhiteSpace(cfg.CustomAccentColor)
            ? cfg.CustomAccentColor.Trim()
            : (cfg.SelectedThemeCardId == "custom" && !string.IsNullOrWhiteSpace(cfg.AccentColor) ? cfg.AccentColor.Trim() : string.Empty);

    public static string CardId(LauncherConfigData cfg)
    {
        var currentAccent = !string.IsNullOrWhiteSpace(cfg.AccentColor)
            ? cfg.AccentColor
            : (!string.IsNullOrWhiteSpace(cfg.SimpleAccentColor) ? cfg.SimpleAccentColor : "#8B5CF6");

        return !string.IsNullOrWhiteSpace(cfg.SelectedThemeCardId)
            ? cfg.SelectedThemeCardId
            : (currentAccent.ToUpperInvariant() switch
            {
                "#06B6D4" or "#0891B2" => "mint",
                "#EAB308" or "#D97706" => "bee",
                "#FB923C" or "#EA580C" or "#F97316" => "parchment",
                "#3B82F6" or "#2563EB" => "cobalt",
                "#E11D48" or "#EF4444" => "crimson",
                "#EC4899" or "#F43F5E" => "rose",
                _ => "zenith"
            });
    }

    public static void ApplyPalette(LauncherConfigData cfg, string cardId, string customAccent, bool materialYou = false)
    {
        cfg.AccentColor = cardId switch
        {
            "mint" => "#06B6D4",
            "bee" => "#EAB308",
            "parchment" => "#FB923C",
            "cobalt" => "#3B82F6",
            "crimson" => "#E11D48",
            "rose" => "#EC4899",
            "custom" => !string.IsNullOrWhiteSpace(customAccent) ? customAccent : "#8B5CF6",
            _ => "#8B5CF6"
        };
        cfg.SimpleAccentColor = cfg.AccentColor;
        cfg.MaterialYouEnabled = materialYou;
        var harmonized = ZenithTheme.GenerateHarmonizedPalette(cfg.AccentColor, "Dark", materialYou);
        cfg.BgColor = harmonized.BgColor;
        cfg.SidebarBgColor = harmonized.SidebarBgColor;
        cfg.SurfaceColor = harmonized.SurfaceColor;
        cfg.CardColor = harmonized.CardColor;
        cfg.PanelColor = harmonized.PanelColor;
        cfg.FieldColor = harmonized.FieldColor;
        cfg.HoverColor = harmonized.HoverColor;
        cfg.BorderDarkColor = harmonized.BorderDarkColor;
        cfg.TextPrimaryColor = harmonized.TextPrimaryColor;
        cfg.TextSecondaryColor = harmonized.TextSecondaryColor;
    }

    public void ScheduleSave(Action request)
    {
        _customSaveDebounceCts?.Cancel();
        _customSaveDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _customSaveDebounceCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(160, token);
                if (!cts.IsCancellationRequested)
                    request();
            }
            catch (OperationCanceledException) { }
        });
    }

    public void CancelSave()
    {
        _customSaveDebounceCts?.Cancel();
        _customSaveDebounceCts?.Dispose();
        _customSaveDebounceCts = null;
    }
}
