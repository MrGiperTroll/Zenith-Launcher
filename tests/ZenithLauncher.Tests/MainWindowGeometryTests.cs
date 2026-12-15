using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Views;

namespace ZenithLauncher.Tests;

public class MainWindowGeometryTests
{
    [AvaloniaTheory]
    [InlineData(1280, 672)]
    [InlineData(1097, 569)]
    public void MainWindowFitsConstrainedWorkingAreaAndKeepsBottomLaunchBarVisible(double workingWidth, double workingHeight)
    {
        using var scope = new TempAppDataScope();
        var window = new MainWindow();
        try
        {
            Assert.True(window.MinWidth <= 920);
            Assert.True(window.MinHeight <= 560);

            bool adapted = window.ApplyWorkingAreaBounds(workingWidth, workingHeight);
            Assert.True(adapted);
            Assert.InRange(window.Width, window.MinWidth, workingWidth);
            Assert.InRange(window.Height, window.MinHeight, workingHeight);

            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var bottomBar = window.FindControl<Panel>("BottomBarHost");
            Assert.NotNull(bottomBar);
            Assert.True(bottomBar.Bounds.Height > 0);

            var bottomLeft = bottomBar.TranslatePoint(new Point(0, bottomBar.Bounds.Height), window);
            Assert.NotNull(bottomLeft);
            Assert.True(bottomLeft.Value.Y <= window.Bounds.Height + 0.5,
                $"BottomLaunchBar bottom ({bottomLeft.Value.Y}) exceeded window height ({window.Bounds.Height}).");
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void ComputeAdaptedWindowBoundsPreservesDefaultSizeOnLargeDesktop()
    {
        var (width, height, minWidth, minHeight) = MainWindow.ComputeAdaptedWindowBounds(
            currentWidth: 1280,
            currentHeight: 780,
            minWidth: 920,
            minHeight: 560,
            workingWidthDip: 1920,
            workingHeightDip: 1040);

        Assert.Equal(1280, width);
        Assert.Equal(780, height);
        Assert.Equal(920, minWidth);
        Assert.Equal(560, minHeight);
    }
}
