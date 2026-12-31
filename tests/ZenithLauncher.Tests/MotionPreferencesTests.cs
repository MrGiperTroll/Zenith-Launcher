using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Tests;

public class MotionPreferencesTests
{
    [Fact]
    public void NewProfilesAreRestrainedAndExplicitLegacyChoicesMigrate()
    {
        var fresh = new LauncherConfigData();
        Assert.True(fresh.UiAnimPageTransitionsEnabled);
        Assert.True(fresh.UiAnimCatalogEnabled ?? fresh.UiAnimPageTransitionsEnabled);
        Assert.False(fresh.UiAnimDetailEffectsEnabled ?? false);
        Assert.False(fresh.UiAnimPopupsEnabled);
        Assert.Equal(MotionTuning.Default, MotionTuning.Normalize(fresh.MotionTuning));

        var previous = JsonSerializer.Deserialize(
            """{"UiAnimPageTransitionsEnabled":false,"UiAnimTabsEnabled":true,"UiAnimPopupsEnabled":true,"SmoothScrollEnabled":false}""",
            LauncherJsonContext.Default.LauncherConfigData)!;
        Assert.False(previous.UiAnimCatalogEnabled);
        Assert.True(previous.UiAnimDetailEffectsEnabled);
        Assert.True(previous.UiAnimPopupsEnabled);
        Assert.False(previous.SmoothScrollEnabled);

        var legacyDisabled = JsonSerializer.Deserialize(
            """{"UiAnimTabsEnabled":false,"UiAnimPopupsEnabled":false}""",
            LauncherJsonContext.Default.LauncherConfigData)!;
        Assert.False(legacyDisabled.UiAnimDetailEffectsEnabled);
        Assert.False(legacyDisabled.UiAnimPopupsEnabled);

        var sparse = JsonSerializer.Deserialize("{}", LauncherJsonContext.Default.LauncherConfigData)!;
        Assert.False(sparse.UiAnimDetailEffectsEnabled);
        Assert.False(sparse.UiAnimPopupsEnabled);
        Assert.True(sparse.UiAnimCatalogEnabled);
    }

    [Fact]
    public void TuningRoundTripsAndOnlyBoundedValuesReachTheEngine()
    {
        var input = new LauncherConfigData
        {
            UiAnimPageTransitionsEnabled = false,
            UiAnimTabsEnabled = false,
            UiAnimCatalogEnabled = true,
            UiAnimDetailEffectsEnabled = true,
            MotionTuning = new()
            {
                NavigationSpeed = int.MaxValue, CatalogSpeed = int.MinValue,
                FeedbackSpeed = 125, NavigationInertia = -10, CatalogInertia = 500,
                ScrollSpeed = 80
            }
        };
        var loaded = JsonSerializer.Deserialize(JsonSerializer.Serialize(input, LauncherJsonContext.Default.LauncherConfigData),
            LauncherJsonContext.Default.LauncherConfigData)!;
        Assert.False(loaded.UiAnimPageTransitionsEnabled);
        Assert.True(loaded.UiAnimCatalogEnabled);
        Assert.True(loaded.UiAnimDetailEffectsEnabled);
        Assert.Equal(new MotionTuning
        {
            NavigationSpeed = 150, CatalogSpeed = 70, FeedbackSpeed = 125,
            NavigationInertia = 0, CatalogInertia = 150, ScrollSpeed = 80
        }, loaded.MotionTuning);
        Assert.Equal(MotionTuning.Default, MotionTuning.Normalize(null));
        var missing = JsonSerializer.Deserialize("""{"MotionTuning":null}""", LauncherJsonContext.Default.LauncherConfigData)!;
        Assert.Equal(MotionTuning.Default, missing.MotionTuning);

        // The original cache uses MemberwiseClone. The immutable nested record
        // must not introduce a mutable shared reference.
        Assert.NotSame(loaded.MotionTuning, MotionTuning.Normalize(loaded.MotionTuning));
    }

    [AvaloniaFact]
    public void SpeedAndInertiaAffectActualPageTracksIndependently()
    {
        static (int frames, double overshoot) Measure(MotionCategory category, MotionTuning tuning)
        {
            ZenithMotion.Configure(true, true, true, true, true, false, true, true, true, false, tuning);
            var first = new Border();
            var second = new Border();
            var host = new Panel { Children = { first, second } };
            var track = new SwipeTrack(host, category, bind: false);
            track.Show(first);
            var window = new Window { Content = host, Width = 1200, Height = 480 };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                track.Show(second, 1);
                bool settled = false;
                track.AfterTransition(() => settled = true);
                int frame = 0;
                double overshoot = 0;
                while (!settled && frame++ < 240)
                {
                    track.Advance(1.0 / 120);
                    overshoot = Math.Max(overshoot, -((second.RenderTransform as TranslateTransform)?.X ?? 0));
                }
                Assert.True(settled);
                Assert.Single(host.Children, page => page.IsVisible);
                return (frame, overshoot);
            }
            finally { window.Close(); }
        }

        try
        {
            ZenithMotion.SetSystemMotionAllowed(true);
            var baseline = Measure(MotionCategory.PageAndCatalog, MotionTuning.Default);
            var fast = Measure(MotionCategory.PageAndCatalog, new() { NavigationSpeed = 150 });
            var slow = Measure(MotionCategory.PageAndCatalog, new() { NavigationSpeed = 70 });
            var unaffected = Measure(MotionCategory.Catalog, new() { NavigationSpeed = 150 });
            Assert.True(fast.frames < baseline.frames && baseline.frames < slow.frames);
            Assert.InRange(Math.Abs(baseline.frames - unaffected.frames), 0, 2);
            var noBounce = Measure(MotionCategory.PageAndCatalog, new() { NavigationInertia = 0, CatalogInertia = 150 });
            var extraBounce = Measure(MotionCategory.Catalog, new() { NavigationInertia = 0, CatalogInertia = 150 });
            Assert.Equal(0, noBounce.overshoot, 6);
            Assert.InRange(baseline.overshoot, 4.5, 6.2);
            Assert.InRange(extraBounce.overshoot, 7, 9);
        }
        finally { RestoreDefaults(); }
    }

    [AvaloniaFact]
    public void RetuningDoesNotJumpAndMasterOrSystemPreferenceSettlesImmediately()
    {
        var first = new Border();
        var second = new Border();
        var host = new Panel { Children = { first, second } };
        var track = new SwipeTrack(host, MotionCategory.Catalog, bind: false);
        track.Show(first);
        var window = new Window { Content = host, Width = 1200, Height = 480 };
        try
        {
            ZenithMotion.SetSystemMotionAllowed(true);
            ZenithMotion.Configure(true, false, true, true, true, false, true, true, true, false,
                new() { CatalogSpeed = 70, CatalogInertia = 150, FeedbackSpeed = 70, ScrollSpeed = 140 });
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.PageAndCatalog));
            Assert.True(ZenithMotion.IsCategoryEnabled(MotionCategory.Catalog));
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.DetailEffects));
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Popups));
            Assert.True(ZenithMotion.IsCategoryEnabled(MotionCategory.InternalTabs));
            Assert.Equal(140 / 100.0, ZenithMotion.ScrollSpeedFactor);
            Assert.Equal(171, ZenithMotion.DurationFor(MotionCategory.Modals, 120));
            Assert.Equal(120, ZenithMotion.DurationFor(MotionCategory.Startup, 120));

            window.Show();
            Dispatcher.UIThread.RunJobs();
            track.Show(second, 1);
            track.Advance(1.0 / 120);
            double x = (second.RenderTransform as TranslateTransform)!.X;
            double velocity = track.SeamVelocity;
            ZenithMotion.Configure(true, false, true, true, true, false, true, true, true, false,
                new() { CatalogSpeed = 150, CatalogInertia = 0, FeedbackSpeed = 150, ScrollSpeed = 80 });
            Assert.Equal(x, (second.RenderTransform as TranslateTransform)!.X, 9);
            Assert.Equal(velocity, track.SeamVelocity, 9);
            track.Advance(1.0 / 120);
            Assert.True((second.RenderTransform as TranslateTransform)!.X < x);
            Assert.Equal(80, ZenithMotion.DurationFor(MotionCategory.Modals, 120));
            Assert.Equal(.8, ZenithMotion.ScrollSpeedFactor);

            ZenithMotion.SetEnabled(false);
            Assert.False(ZenithMotion.IsSmoothScrollEnabled);
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Catalog));
            Assert.False(first.IsVisible);
            Assert.True(second.IsVisible && second.IsHitTestVisible);
            Assert.Equal(0, (second.RenderTransform as TranslateTransform)!.X);
            ZenithMotion.SetEnabled(true);
            Assert.True(ZenithMotion.IsSmoothScrollEnabled);
            Assert.Equal(150, ZenithMotion.CurrentTuning.CatalogSpeed);

            track.Show(first, -1);
            track.Advance(1.0 / 120);
            ZenithMotion.SetSystemMotionAllowed(false);
            Assert.False(ZenithMotion.IsSmoothScrollEnabled);
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Catalog));
            Assert.False(second.IsVisible);
            Assert.True(first.IsVisible && first.IsHitTestVisible);
            Assert.Equal(0, (first.RenderTransform as TranslateTransform)!.X);
            ZenithMotion.SetSystemMotionAllowed(true);
            Assert.True(ZenithMotion.IsCategoryEnabled(MotionCategory.Catalog));
            Assert.True(ZenithMotion.IsSmoothScrollEnabled);
            Assert.Equal(0, ZenithMotion.CurrentTuning.CatalogInertia);
        }
        finally { window.Close(); RestoreDefaults(); }
    }

    private static void RestoreDefaults()
    {
        ZenithMotion.SetSystemMotionAllowed(true);
        ZenithMotion.Configure(true, true, true, true, true, true, true, true);
    }
}