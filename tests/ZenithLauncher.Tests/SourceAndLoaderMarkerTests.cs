using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using SkiaSharp;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;

namespace ZenithLauncher.Tests;

public class SourceAndLoaderMarkerTests
{
    [AvaloniaFact]
    public void CatalogButtonKeepsNamedSourceAndShowsOnlySelectedProviderMarkers()
    {
        var vm = new SourceFilterViewModel(ContentSource.All, _ => { });
        var view = new SourceFilterDropdown { DataContext = vm };
        var window = new Window { Content = view, Width = 290, Height = 70 };
        try
        {
            window.Show();
            var button = Assert.IsType<Button>(view.GetVisualDescendants().Single(x => x.Name == "DropdownTriggerBtn"));
            void Check(ContentSource source, string label, int iconsIncludingChevron, bool hasCurseForgeMarker)
            {
                vm.SetSource(source);
                Dispatcher.UIThread.RunJobs();
                var visuals = button.GetVisualDescendants().Where(x => x.IsEffectivelyVisible).ToArray();
                Assert.Contains(visuals.OfType<TextBlock>(), t => t.Text == label);
                Assert.Equal(iconsIncludingChevron, visuals.OfType<PathIcon>().Count());
                Assert.Equal(hasCurseForgeMarker, visuals.OfType<TextBlock>().Any(t => t.Text == "CF"));
            }
            Check(ContentSource.All, "Modrinth, CurseForge", 2, true);
            Check(ContentSource.CurseForge, "CurseForge", 1, true);
            Check(ContentSource.Modrinth, "Modrinth", 2, false);
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData("vanilla", 128, 12, 255)]
    [InlineData("forge", 96, 27, 255)]
    public void PackagedLoaderMarkersHaveTransparentSurroundingsAndOpaqueArtwork(string loader, int side, int y, int alpha)
    {
        using var image = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "Assets", "Loaders", loader + ".png"));
        Assert.NotNull(image);
        Assert.Equal(side, image.Width);
        Assert.Equal(side, image.Height);
        // Both positions fell inside the old opaque plate, not just its already transparent corners.
        Assert.Equal(0, image.GetPixel(side / 2, side / 16).Alpha);
        Assert.Equal(0, image.GetPixel(side / 16, side / 2).Alpha);
        var artX = loader == "forge" ? side / 2 : 7 * side / 10;
        Assert.Equal(alpha, image.GetPixel(artX, y).Alpha);
    }
}