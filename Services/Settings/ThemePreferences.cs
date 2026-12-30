using System;
using System.IO;
using System.Threading;
using ZenithLauncher.Models;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Services.Settings;

internal sealed class ThemePreferences(TimeProvider? clock = null)
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private PendingSave? _pending;

    private sealed class PendingSave(Action save)
    {
        public readonly Action Save = save;
        public ITimer? Timer;
    }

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
        var harmonized = ZenithTheme.GenerateHarmonizedPalette(cfg.AccentColor, cfg.ThemeMode, materialYou);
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
        ArgumentNullException.ThrowIfNull(request);
        var next = new PendingSave(request);
        PendingSave? previous;
        lock (_gate)
        {
            // Create the one-shot timer before replacing the pending request. Its callback
            // must take the same lock and therefore cannot run a partially installed save.
            next.Timer = _clock.CreateTimer(_ => RunScheduled(next), null,
                TimeSpan.FromMilliseconds(160), Timeout.InfiniteTimeSpan);
            previous = _pending;
            _pending = next;
        }
        previous?.Timer?.Dispose();
    }

    private void RunScheduled(PendingSave candidate)
    {
        lock (_gate)
        {
            // A disposed timer may already have queued a callback.
            if (!ReferenceEquals(_pending, candidate)) return;
            _pending = null;
        }
        candidate.Timer?.Dispose();
        try { candidate.Save(); }
        catch (Exception ex) { LauncherLog.Error("Failed to persist scheduled theme preferences", ex); }
    }

    private PendingSave? TakePending()
    {
        lock (_gate)
        {
            var pending = _pending;
            _pending = null;
            return pending;
        }
    }

    public void FlushPending()
    {
        var pending = TakePending();
        pending?.Timer?.Dispose();
        pending?.Save();
    }

    public void CancelSave() => TakePending()?.Timer?.Dispose();
}
