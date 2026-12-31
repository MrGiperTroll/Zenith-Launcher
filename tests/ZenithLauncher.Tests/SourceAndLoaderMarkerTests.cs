using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.Services;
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
                Assert.Equal(hasCurseForgeMarker, visuals.OfType<Image>().Any(t => t.Name == "CurseForgeSourceMarker"));
            }
            Check(ContentSource.All, "Modrinth, CurseForge", 2, true);
            Check(ContentSource.CurseForge, "CurseForge", 1, true);
            Check(ContentSource.Modrinth, "Modrinth", 2, false);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CurseForgeUsesSharedOrangeMarkerInClosedAndOpenCatalogSelector()
    {
        var vm = new SourceFilterViewModel(ContentSource.All, _ => { });
        var view = new SourceFilterDropdown { DataContext = vm };
        var window = new Window { Content = view, Width = 300, Height = 140 };
        var previousMotion = ZenithMotion.IsSystemMotionAllowed;
        try
        {
            ZenithMotion.SetSystemMotionAllowed(false);
            window.Show();
            foreach (var theme in new[] { "Dark", "Light" })
            {
                ZenithTheme.Apply(new LauncherConfigData { ThemeMode = theme });
                vm.SetSource(ContentSource.All);
                Dispatcher.UIThread.RunJobs();
                var button = view.FindControl<Button>("DropdownTriggerBtn")!;
                var closed = view.FindControl<Image>("CurseForgeSourceMarker")!;
                Assert.Same(Assert.IsType<Bitmap>(LoaderIconService.CurseForgeCatalogMarker), closed.Source);
                Assert.NotSame(LoaderIconService.ForgeMarker, closed.Source);
                CaptureVisual(button, "catalog-source-" + theme);

                var flyout = Assert.IsType<Flyout>(button.Flyout);
                flyout.ShowAt(button);
                Dispatcher.UIThread.RunJobs();
                var content = Assert.IsAssignableFrom<Control>(flyout.Content);
                var open = Assert.Single(content.GetVisualDescendants().OfType<Image>(), i => i.Classes.Contains("cfSourceGlyph"));
                var toggle = Assert.Single(open.GetVisualAncestors().OfType<ToggleButton>());
                Assert.True(toggle.IsChecked);
                Assert.Same(closed.Source, open.Source);
                Assert.Equal(closed.Width, open.Width);
                Assert.Equal(closed.Height, open.Height);

                CaptureVisual(content, "catalog-popup-" + theme + "-selected");
                vm.SetSource(ContentSource.Modrinth);
                Dispatcher.UIThread.RunJobs();
                Assert.False(toggle.IsChecked);
                Assert.Same(closed.Source, open.Source);
                CaptureVisual(content, "catalog-popup-" + theme + "-normal");
                flyout.Hide();
            }
        }
        finally
        {
            window.Close();
            ZenithTheme.Apply(new LauncherConfigData());
            ZenithMotion.SetSystemMotionAllowed(previousMotion);
        }
    }

    // Optional visual evidence from the actual Avalonia controls, without opening or
    // sampling a desktop window. Normal CI does not write image artifacts.
    private static void CaptureVisual(Control visual, string name)
    {
        var directory = Environment.GetEnvironmentVariable("ZENITH_ICON_QA_DIR");
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;
        foreach (var scale in new[] { 1d, 1.75d })
        {
            var size = visual.Bounds.Size;
            using var target = new RenderTargetBitmap(
                new PixelSize(Math.Max(1, (int)Math.Ceiling(size.Width * scale)), Math.Max(1, (int)Math.Ceiling(size.Height * scale))),
                new Vector(96 * scale, 96 * scale));
            target.Render(visual);
            target.Save(Path.Combine(directory, name + "-" + (int)(100 * scale) + ".png"), PngBitmapEncoderOptions.Default);
        }
    }

    [AvaloniaFact]
    public void RealProfileLoaderPopupRendersForgeAndVanillaMarkers()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var vm = new CreateProfileViewModel(service, new ModLoaderService(), false, true, false, false, false, () => 3072, false);
        var view = new CreateProfileView { DataContext = vm };
        var window = new Window { Content = view, Width = 1080, Height = 640 };
        var previousMotion = ZenithMotion.IsSystemMotionAllowed;
        try
        {
            ZenithMotion.SetSystemMotionAllowed(false);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var selector = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), c => ReferenceEquals(c.ItemsSource, vm.AvailableLoaders));
            selector.ApplyTemplate();
            var popup = TemplateExtensions.GetTemplateDescendants(selector).OfType<Popup>()
                .Single(p => p.Name == "PART_Popup");
            selector.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            var child = Assert.IsAssignableFrom<Control>(popup.Child);
            Assert.True(popup.IsOpen);
            var forgeLabel = Assert.Single(child.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Forge");
            var forgeRow = Assert.IsType<StackPanel>(forgeLabel.Parent);
            Assert.Contains(forgeRow.GetVisualDescendants().OfType<Image>(), i => ReferenceEquals(i.Source, LoaderIconService.ForgeMarker));
            Assert.Contains(child.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Vanilla");
            CaptureVisual(child, "profile-loader-popup");
            selector.IsDropDownOpen = false;
        }
        finally
        {
            window.Close();
            ZenithMotion.SetSystemMotionAllowed(previousMotion);
        }
    }
    [Fact]
    public void OrangeCatalogMarkerChangesOnlyForgePaletteNotTheOriginalArtwork()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Assets", "Loaders");
        var forgePath = Path.Combine(dir, "forge.png");
        Assert.Equal("4E02A73C007C430D23BE460B93A47FE232D17E8C6AA1AEC89DD2B3FF60A0E7CF",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(forgePath))));
        using var forge = SKBitmap.Decode(forgePath);
        using var tinted = SKBitmap.Decode(Path.Combine(dir, "curseforge-marker.png"));
        Assert.Equal(forge.Width, tinted.Width);
        Assert.Equal(forge.Height, tinted.Height);
        var palette = new HashSet<SKColor>();
        for (int y = 0; y < forge.Height; y++)
            for (int x = 0; x < forge.Width; x++)
            {
                var original = forge.GetPixel(x, y);
                var orange = tinted.GetPixel(x, y);
                Assert.Equal(original.Alpha, orange.Alpha);
                if (orange.Alpha != 0) palette.Add(orange);
            }
        Assert.Equal(4, palette.Count);
        Assert.Contains(new SKColor(241, 100, 54), palette);
        Assert.All(palette, color => Assert.True(color.Red > color.Green && color.Green > color.Blue));
    }

    [AvaloniaFact]
    public void ElyAccountSignInUsesOriginalPixelGeometryAndKeepsProviderLabelInBothThemes()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);
        var view = new AccountsView { DataContext = vm.AccountsVm };
        var window = new Window { Content = view, Width = 860, Height = 580 };
        try
        {
            window.Show();
            foreach (var theme in new[] { "Dark", "Light" })
            {
                ZenithTheme.Apply(new LauncherConfigData { ThemeMode = theme });
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var marker = view.FindControl<PathIcon>("ElyBySignInMarker")!;
                var button = Assert.Single(marker.GetVisualAncestors().OfType<Button>(), b => b.Classes.Contains("methodBtn"));
                Assert.Same(vm.AccountsVm.LoginElyByCommand, button.Command);
                Assert.Contains(button.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == "Ely.by");
                Assert.DoesNotContain(button.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == "E");
                Assert.True(marker.IsEffectivelyVisible);
                Assert.Equal(22, marker.Width);
                Assert.Equal(10, marker.Height);
                var geometry = Assert.IsAssignableFrom<Geometry>(marker.Data);
                Assert.Equal(11, geometry.Bounds.Width);
                Assert.Equal(5, geometry.Bounds.Height);
                CaptureVisual(button, "ely-signin-" + theme);
            }
        }
        finally { window.Close(); ZenithTheme.Apply(new LauncherConfigData()); }
    }

    [Fact]
    public void ForgeArtworkFillsTheOriginalSquareWithoutDistortionOrBacking()
    {
        using var image = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "Assets", "Loaders", "forge.png"));
        Assert.NotNull(image);
        Assert.Equal(96, image.Width);
        Assert.Equal(96, image.Height);
        var opaque = new List<(int X, int Y)>();
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                if (image.GetPixel(x, y).Alpha != 0) opaque.Add((x, y));
        Assert.Equal(4256, opaque.Count);
        Assert.Equal(2, opaque.Min(p => p.X));
        Assert.Equal(93, opaque.Max(p => p.X));
        Assert.Equal(12, opaque.Min(p => p.Y));
        Assert.Equal(83, opaque.Max(p => p.Y));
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