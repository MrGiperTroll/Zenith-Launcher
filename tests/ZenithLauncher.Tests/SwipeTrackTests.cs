using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Tests;

public class SwipeTrackTests
{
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
        static double X(Control page) => ElementComposition.GetElementVisual(page)!.Translation.X;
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
