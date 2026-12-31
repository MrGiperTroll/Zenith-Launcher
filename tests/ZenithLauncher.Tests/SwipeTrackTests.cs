using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using ZenithLauncher.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Tests;

public class SwipeTrackTests
{
    [AvaloniaFact]
    public void RapidSelection_SkipsUnseenContentAndMovesTheSnowWithTheDestination()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        var first = new Border();
        var skipped = new Border();
        var list = new ListBox { ItemsSource = Enumerable.Range(1, 80).ToArray() };
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Visible);
        var card = new Border();
        SnowCollider.SetIsEnabled(card, true);
        SnowCollider.SetPageKey(card, "Catalog:Mods");
        SnowCollider.SetSurfaceId(card, "rapid-test");
        var last = new Panel { Children = { card, list } };
        var host = new Panel { Children = { first, skipped, last } };
        var track = new SwipeTrack(host, bind: false);
        track.Show(first);
        var window = new Window { Content = host, Width = 720, Height = 480 };
        bool active = SnowColliderRegistry.IsCollectionActive;
        try
        {
            SnowColliderRegistry.IsCollectionActive = true;
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            track.Show(skipped);
            track.Show(last);
            window.UpdateLayout();
            Assert.False(skipped.IsVisible);
            Assert.True(last.IsVisible);
            var bar = list.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
            Assert.Equal(0, bar.Opacity);
            var snapshots = new List<ColliderSnapshot>();
            SnowColliderRegistry.CollectSnapshots(host, snapshots);
            var moving = Assert.Single(snapshots, item => item.SurfaceId == "rapid-test");
            Assert.Equal(host.Bounds.Width, moving.Left, 1);
            Assert.True(moving.HasClipRect);
            Assert.Equal(host.Bounds.Width, moving.ClipRight, 1);
            ZenithMotion.SetEnabled(false);
            window.UpdateLayout();
            Assert.Equal(1, bar.Opacity);
            SnowColliderRegistry.CollectSnapshots(host, snapshots);
            Assert.Equal(0, Assert.Single(snapshots, item => item.SurfaceId == "rapid-test").Left);
        }
        finally
        {
            window.Close();
            SnowColliderRegistry.IsCollectionActive = active;
            ZenithMotion.SetEnabled(true);
        }
    }

    [Fact]
    public void Spring_ContinuesVelocityAfterRetargetAndIsRefreshRateIndependent()
    {
        MotionSpring at60 = new(), at120 = new();
        at60.Reset(0); at120.Reset(0);
        at60.Retarget(1); at120.Retarget(1);
        for (int i = 0; i < 4; i++) at60.Step(1.0 / 60, 45);
        for (int i = 0; i < 8; i++) at120.Step(1.0 / 120, 45);
        Assert.Equal(at60.Value, at120.Value, 9);
        Assert.Equal(at60.Velocity, at120.Velocity, 9);
        Assert.InRange(at60.Value, 0.7, 0.9);
        var position = at60.Value;
        var velocity = at60.Velocity;
        at60.Retarget(0);
        Assert.Equal(position, at60.Value);
        Assert.Equal(velocity, at60.Velocity);
        at60.Step(0.001, 45);
        Assert.True(at60.Value > position); // inertia continues briefly before reversing
        Assert.True(at60.Velocity > 0 && at60.Velocity < velocity);
        for (int i = 0; i < 60 && !at60.IsSettled(0.001, 0.08); i++) at60.Step(1.0 / 120, 45);
        Assert.True(at60.IsSettled(0.001, 0.08));
        Assert.True(at60.Value >= 0);
    }

    [Theory]
    [InlineData(720, false)]
    [InlineData(1200, false)]
    [InlineData(720, true)]
    [InlineData(1200, true)]
    public void ExpressiveSpatialSpring_ReturnsGraduallyAndSettlesSubpixelAtEitherRefreshRate(double width, bool fast)
    {
        double frequency = fast ? SpatialMotionProfile.FastFrequency : SpatialMotionProfile.DefaultFrequency;
        double damping = SpatialMotionProfile.Damping(5.5 / width, fast);
        (double peak, double time, double returnTime, double finalDistance) Simulate(int hz)
        {
            MotionSpring spring = new();
            spring.Reset(1);
            spring.Retarget(0);
            double peak = 0;
            int peakFrame = 0, frame = 0;
            for (; frame < 2 * hz; frame++)
            {
                spring.Step(1.0 / hz, frequency, damping);
                double over = -spring.Value * width;
                if (over > peak) { peak = over; peakFrame = frame; }
                if (spring.IsSettled(SpatialMotionProfile.SettlePosition / width, SpatialMotionProfile.SettleVelocity / width)) break;
            }
            return (peak, (frame + 1.0) / hz, (frame - peakFrame) / (double)hz, Math.Abs(spring.Value * width));
        }
        var at60 = Simulate(60);
        var at120 = Simulate(120);
        Assert.InRange(at60.peak, 4.5, 6.2);
        Assert.InRange(at120.peak, 4.5, 6.2);
        Assert.InRange(at60.time, 0.28, 0.45);
        Assert.InRange(at120.time, 0.28, 0.45);
        Assert.InRange(at60.returnTime, 0.10, 0.26);
        Assert.InRange(at120.returnTime, 0.10, 0.26);
        Assert.InRange(Math.Abs(at60.peak - at120.peak), 0, 1.2);
        Assert.InRange(at60.finalDistance, 0, SpatialMotionProfile.SettlePosition);
        Assert.InRange(at120.finalDistance, 0, SpatialMotionProfile.SettlePosition);
    }

    [Fact]
    public void FirstFrameAfterSlowMount_CannotConsumeEntireSpring()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        long second = System.Diagnostics.Stopwatch.Frequency;
        MotionFrameClock clock = new();
        clock.Start(now - second);
        double dt = clock.Tick(now);
        Assert.InRange(dt, 0.016, 0.017);
        MotionSpring spring = new();
        spring.Reset(1);
        spring.Retarget(0);
        spring.Step(dt, SpatialMotionProfile.DefaultFrequency, 0.8);
        Assert.InRange(spring.Value, 0.92, 0.96);
        Assert.InRange(clock.Tick(now + second), 0.039, 0.0401);
    }

    [AvaloniaFact]
    public void LiveSeam_RetargetKeepsPositionVelocityAndTransfersToThirdSurface()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        var first = new Border();
        var middle = new Border();
        var last = new Border();
        var host = new Panel { Children = { first, middle, last } };
        var track = new SwipeTrack(host, bind: false);
        track.Show(first);
        var window = new Window { Content = host, Width = 720, Height = 480 };
        static double X(Control page) => (page.RenderTransform as TranslateTransform)?.X ?? 0;
        try
        {
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            track.Show(middle, 1);
            track.Advance(1.0 / 60);
            track.Advance(1.0 / 60);
            double previousFirst = X(first);
            double previousMiddle = X(middle);
            double speed = track.SeamVelocity;
            Assert.True(speed < 0);
            Assert.Equal(host.Bounds.Width, previousMiddle - previousFirst, 2);
            track.Show(first, -1);
            Assert.Equal(previousFirst, X(first), 2);
            Assert.Equal(previousMiddle, X(middle), 2);
            Assert.Equal(speed, track.SeamVelocity);
            track.Advance(0.001);
            Assert.True(track.SeamVelocity < 0); // reversing doesn't teleport or instantly negate inertia
            Assert.Equal(host.Bounds.Width, X(middle) - X(first), 2);
            for (int i = 0; i < 8 && track.SeamVelocity <= 0; i++) track.Advance(1.0 / 120);
            Assert.True(track.SeamVelocity > 0);
            for (int i = 0; i < 100; i++) track.Advance(1.0 / 120);
            Assert.Same(first, Assert.Single(host.Children, p => p.IsVisible));

            track.Show(middle, 1);
            track.Advance(1.0 / 60);
            track.Advance(1.0 / 60);
            speed = track.SeamVelocity;
            track.Show(last, 1);
            Assert.Equal(speed, track.SeamVelocity);
            Assert.False(last.IsVisible);
            for (int i = 0; i < 30 && !last.IsVisible; i++)
            {
                Assert.Equal(host.Bounds.Width, X(middle) - X(first), 2);
                track.Advance(1.0 / 120);
            }
            Assert.True(last.IsVisible);
            Assert.True(track.SeamVelocity < 0); // onward travel receives momentum from the preceding seam
            Assert.False(first.IsVisible);
            Assert.Equal(host.Bounds.Width, X(last) - X(middle), 2);
            for (int i = 0; i < 100; i++) track.Advance(1.0 / 120);
            Assert.Same(last, Assert.Single(host.Children, p => p.IsVisible));
            Assert.Equal(0, X(last));
        }
        finally
        {
            window.Close();
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }

    [AvaloniaFact]
    public void LiveSeam_ReboundsBothDirectionsWithStableSnowClipAndRetargets()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        var first = new Border();
        var snowCard = new Border();
        var middle = new Panel { Children = { snowCard } };
        var last = new Border();
        SnowCollider.SetIsEnabled(snowCard, true);
        SnowCollider.SetPageKey(snowCard, "Catalog:Mods");
        SnowCollider.SetSurfaceId(snowCard, "bounce");
        var host = new Panel { Children = { first, middle, last } };
        var track = new SwipeTrack(host, bind: false);
        track.Show(first);
        var window = new Window { Content = host, Width = 720, Height = 480 };
        static double X(Control page) => (page.RenderTransform as TranslateTransform)?.X ?? 0;
        bool active = SnowColliderRegistry.IsCollectionActive;
        try
        {
            SnowColliderRegistry.IsCollectionActive = true;
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(host.Background);
            track.Show(middle, 1);
            window.UpdateLayout();

            double peak = 0;
            for (int i = 0; i < 70 && first.IsVisible; i++)
            {
                track.Advance(1.0 / 120);
                peak = Math.Min(peak, X(middle));
                if (X(middle) < -5)
                    break;
                Assert.Equal(host.Bounds.Width, X(middle) - X(first), 2);
            }
            Assert.InRange(peak, -8.5, -3.5);
            Assert.True(middle.IsHitTestVisible);
            Assert.Equal(host.Bounds.Width, X(middle) - X(first), 2);
            window.UpdateLayout();
            var snapshots = new List<ColliderSnapshot>();
            SnowColliderRegistry.CollectSnapshots(host, snapshots);
            var collider = Assert.Single(snapshots, item => item.SurfaceId == "bounce");
            Assert.Equal(X(middle), collider.Left, 1);
            Assert.Equal(0, collider.ClipLeft, 1);
            Assert.Equal(host.Bounds.Width, collider.ClipRight, 1);

            // Pick the third destination while middle is rebounding: no snap
            // back to zero or sudden reversal of the inherited velocity.
            var midX = X(middle);
            var velocity = track.SeamVelocity;
            track.Show(last, 1);
            Assert.Equal(midX, X(middle), 2);
            Assert.Equal(velocity, track.SeamVelocity);
            Assert.False(first.IsVisible);
            Assert.Equal(host.Bounds.Width, X(last) - X(middle), 2);
            for (int i = 0; i < 100; i++)
                track.Advance(1.0 / 120);
            Assert.Same(last, Assert.Single(host.Children, p => p.IsVisible));

            track.Show(first, -1);
            peak = 0;
            for (int i = 0; i < 70 && last.IsVisible; i++)
            {
                track.Advance(1.0 / 120);
                peak = Math.Max(peak, X(first));
                if (X(first) > 5)
                    break;
                Assert.Equal(host.Bounds.Width, X(last) - X(first), 2);
            }
            Assert.InRange(peak, 3.5, 8.5);
            Assert.Equal(host.Bounds.Width, X(last) - X(first), 2);

            // Reverse direction while the old page is beyond its resting edge.
            var firstX = X(first);
            var lastX = X(last);
            velocity = track.SeamVelocity;
            track.Show(last, 1);
            Assert.Equal(firstX, X(first), 2);
            Assert.Equal(lastX, X(last), 2);
            Assert.Equal(velocity, track.SeamVelocity);
            ZenithMotion.SetEnabled(false);
            Assert.Same(last, Assert.Single(host.Children, p => p.IsVisible));
            Assert.Equal(0, X(last));
        }
        finally
        {
            window.Close();
            SnowColliderRegistry.IsCollectionActive = active;
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }

    [AvaloniaFact]
    public void Indicator_RetargetUsesCurrentRectangleAndNeverInverts()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        var first = new Button { Width = 100, Height = 40, Classes = { "active" } };
        var last = new Button { Width = 190, Height = 40 };
        var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { first, last } };
        var indicator = new TabIndicator { Child = panel };
        var window = new Window { Content = indicator, Width = 560, Height = 180 };
        try
        {
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var start = indicator.DrawnBounds;
            Assert.Equal(100, start.Width);
            first.Classes.Remove("active");
            last.Classes.Add("active");
            indicator.Advance(1.0 / 60);
            indicator.Advance(1.0 / 60);
            var mid = indicator.DrawnBounds;
            Assert.InRange(mid.Center.X, start.Center.X + 5, last.Bounds.Center.X - 5);
            Assert.InRange(mid.Width, 100, 190);
            last.Classes.Remove("active");
            first.Classes.Add("active");
            Assert.Equal(mid, indicator.DrawnBounds);
            indicator.Advance(0.001);
            Assert.True(indicator.DrawnBounds.Center.X > mid.Center.X);
            Assert.True(indicator.DrawnBounds.Width > 0);
            ZenithMotion.SetEnabled(false);
            Assert.Equal(start, indicator.DrawnBounds);
        }
        finally
        {
            window.Close();
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }

    [AvaloniaFact]
    public void Indicator_LightlyOvershootsCenterAndReturnsAsOnePositiveRectangle()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        var first = new Button { Width = 100, Height = 40, Classes = { "active" } };
        var middle = new Button { Width = 140, Height = 40 };
        var last = new Button { Width = 130, Height = 40 };
        var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { first, middle, last } };
        var indicator = new TabIndicator { Child = panel };
        var window = new Window { Content = indicator, Width = 560, Height = 180 };
        try
        {
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var target = middle.Bounds.Translate(panel.Bounds.Position);
            first.Classes.Remove("active");
            middle.Classes.Add("active");
            double beyond = 0;
            for (int i = 0; i < 100; i++)
            {
                indicator.Advance(1.0 / 120);
                beyond = Math.Max(beyond, indicator.DrawnBounds.Center.X - target.Center.X);
                Assert.InRange(indicator.DrawnBounds.Width, 100, target.Width + 0.01);
            }
            Assert.InRange(beyond, 0.35, 2.0);
            Assert.Equal(target, indicator.DrawnBounds);
        }
        finally
        {
            window.Close();
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }

    [AvaloniaFact]
    public void FirstArrivalActivatesContentBeforeSoftTailAndFinalSnapIsSubpixel()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        var first = new Border();
        var next = new Border();
        var host = new Panel { Children = { first, next } };
        var track = new SwipeTrack(host, bind: false);
        track.Show(first);
        var window = new Window { Content = host, Width = 1200, Height = 480 };
        static double X(Control page) => (page.RenderTransform as TranslateTransform)?.X ?? 0;
        try
        {
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            track.Show(next, 1);
            int arrivals = 0, settled = 0;
            track.AfterArrival(() => arrivals++);
            track.AfterTransition(() => settled++);
            int frame = 0;
            double prior = X(next);
            for (; frame < 100 && arrivals == 0; frame++)
            {
                prior = X(next);
                track.Advance(1.0 / 120);
            }
            Assert.Equal(1, arrivals);
            Assert.Equal(0, settled);
            Assert.True(first.IsVisible && next.IsVisible && next.IsHitTestVisible);
            int arrivalFrame = frame;
            for (; frame < 120 && settled == 0; frame++)
            {
                prior = X(next);
                track.Advance(1.0 / 120);
            }
            Assert.Equal(1, arrivals);
            Assert.Equal(1, settled);
            Assert.InRange((frame - arrivalFrame) / 120.0, 0.18, 0.4);
            Assert.InRange(Math.Abs(prior - X(next)), 0, 0.5);
            Assert.Same(next, Assert.Single(host.Children, p => p.IsVisible));
            Assert.Equal(0, X(next));
        }
        finally
        {
            window.Close();
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }

    [AvaloniaFact]
    public void Swipe_ReversesAndCoalescesThenFinishesOnDisable()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        var first = new Border();
        var middle = new Border();
        var last = new Border();
        var host = new Panel { Children = { first, middle, last } };
        var track = new SwipeTrack(host, bind: false);
        track.Show(first);
        var window = new Window { Content = host, Width = 720, Height = 480 };
        static double X(Control page) => (page.RenderTransform as TranslateTransform)?.X ?? 0;
        try
        {
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            track.Show(last);
            int cleanupCount = 0;
            track.AfterTransition(() => cleanupCount++);
            Assert.True(first.IsVisible && last.IsVisible);
            Assert.False(middle.IsVisible);
            Assert.False(first.IsHitTestVisible);
            Assert.Equal(host.Bounds.Width, X(last) - X(first), 2);
            var previous = X(first);
            track.Show(first);
            Assert.Equal(previous, X(first), 2);
            Assert.False(last.IsHitTestVisible);
            window.Width = 610;
            window.UpdateLayout();
            Assert.Equal(host.Bounds.Width, X(last) - X(first), 2);
            track.Show(middle);
            Assert.Equal(0, cleanupCount);
            ZenithMotion.Configure(true, true, false, true, true, true, true);
            Assert.Equal(1, cleanupCount);
            Assert.Same(middle, Assert.Single(host.Children, p => p.IsVisible));
            Assert.All(host.Children, page =>
            {
                Assert.True(page.IsHitTestVisible);
                Assert.Equal(0, X(page));
                Assert.Equal(1, page.Opacity);
            });
            track.Show(first);
            Assert.Same(first, Assert.Single(host.Children, p => p.IsVisible));
        }
        finally
        {
            window.Close();
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }

    [AvaloniaFact]
    public void SystemReducedMotion_SnapsInsteadOfSlidingAndRestoresPreviousSetting()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: false);
        var first = new Border();
        var second = new Border();
        var host = new Panel { Children = { first, second } };
        var track = new SwipeTrack(host, bind: false);
        track.Show(first);
        var window = new Window { Content = host, Width = 720, Height = 480 };
        try
        {
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(ZenithMotion.IsSystemMotionAllowed);
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.InternalTabs));
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Startup));
            Assert.False(ZenithMotion.IsSmoothScrollEnabled);
            track.Show(second);
            int finished = 0;
            track.AfterTransition(() => finished++);
            Assert.Equal(1, finished);
            Assert.Same(second, Assert.Single(host.Children, p => p.IsVisible));
            Assert.True(second.IsHitTestVisible);
            Assert.Equal(0, (second.RenderTransform as TranslateTransform)?.X ?? 0);
            using (new TestSystemMotionScope(allowed: true))
            {
                track.Show(first);
                Assert.True(first.IsVisible && second.IsVisible);
            }
            Assert.False(ZenithMotion.IsSystemMotionAllowed);
            Assert.Same(first, Assert.Single(host.Children, p => p.IsVisible));
            Assert.True(first.IsHitTestVisible);
            Assert.Equal(0, (first.RenderTransform as TranslateTransform)?.X ?? 0);
        }
        finally
        {
            window.Close();
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }
}
