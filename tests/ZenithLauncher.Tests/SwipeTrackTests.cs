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
        spring.Step(dt, 47);
        Assert.InRange(spring.Value, 0.79, 0.85);
        Assert.InRange(clock.Tick(now + second), 0.039, 0.0401);
    }

    [AvaloniaFact]
    public void LiveSeam_RetargetKeepsPositionVelocityAndTransfersToThirdSurface()
    {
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
            track.Advance(1.0 / 60);
            Assert.True(track.SeamVelocity > 0);
            for (int i = 0; i < 40; i++) track.Advance(1.0 / 120);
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
            for (int i = 0; i < 45; i++) track.Advance(1.0 / 120);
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
    public void Indicator_RetargetUsesCurrentRectangleAndNeverInverts()
    {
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
    public void Swipe_ReversesAndCoalescesThenFinishesOnDisable()
    {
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
}
