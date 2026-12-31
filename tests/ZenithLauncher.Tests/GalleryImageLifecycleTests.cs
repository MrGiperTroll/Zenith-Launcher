using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SkiaSharp;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Tests;

public sealed class GalleryImageLifecycleTests
{
    private static byte[] TestPng()
    {
        using var bitmap = new SKBitmap(4, 4);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    [AvaloniaFact]
    public async Task UnloadRetiresInflightConsumerWithoutWaitingForSharedImageDownload()
    {
        using var item = new ModrinthGalleryItem { Url = "https://example.invalid/gallery.png" };
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldLoad = item.LoadImageAsync(_ =>
        {
            started.TrySetResult(true);
            return pending.Task;
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            item.UnloadImage();
            await oldLoad.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(pending.Task.IsCompleted);
            pending.SetResult(TestPng());
            Dispatcher.UIThread.RunJobs();
            Assert.Null(item.Image);
            Assert.False(item.HasImage);
        }
        finally { pending.TrySetResult(null); }
    }

    [AvaloniaFact]
    public async Task ReopeningGalleryAcceptsOnlyNewRequestAndReleasesCurrentBitmapOnUnload()
    {
        using var item = new ModrinthGalleryItem { Url = "https://example.invalid/gallery.png" };
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldLoad = item.LoadImageAsync(_ =>
        {
            started.TrySetResult(true);
            return pending.Task;
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            item.UnloadImage();
            var bytes = TestPng();
            await item.LoadImageAsync(_ => Task.FromResult<byte[]?>(bytes)).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(item.HasImage);
            var current = Assert.IsType<Avalonia.Media.Imaging.Bitmap>(item.Image);
            pending.SetResult(bytes);
            await oldLoad.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(current, item.Image);
            item.UnloadImage();
            Assert.Null(item.Image);
            Assert.False(item.HasImage);
        }
        finally { pending.TrySetResult(null); }
    }

    public sealed class GalleryFixture(ModrinthGalleryItem item)
    {
        public IReadOnlyList<ModrinthGalleryItem> GalleryItems { get; } = new[] { item };
    }

    [AvaloniaFact]
    public async Task MetadataDoesNotDecodeGalleryUntilVisibleAndKeepsSeparateHeaderSource()
    {
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var item = new ModrinthGalleryItem
        {
            Url = "https://example.invalid/featured.png",
            Featured = true,
            ImageProviderOverride = _ => Task.FromResult<byte[]?>(TestPng())
        };
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModrinthGalleryItem.HasImage) && item.HasImage)
                loaded.TrySetResult(true);
        };
        using var full = new ModrinthFullProject { Gallery = new() { item } };
        ZenithLauncher.Services.Catalog.CatalogProjectDetailsHelper.ApplyModrinthMetadata(full, new(), "Test");
        Assert.Equal(item.Url, full.HeaderImageUrl);
        Assert.False(item.HasImageRequest);
        var view = new ZenithLauncher.Views.Catalog.ProjectGalleryTab
        {
            DataContext = new GalleryFixture(item),
            IsVisible = false
        };
        var window = new Window { Content = new ScrollViewer { Content = view }, Width = 760, Height = 460 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(item.HasImageRequest);
            view.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(item.Image);
            Assert.Contains(view.GetVisualDescendants().OfType<Image>(), image => ReferenceEquals(image.Source, item.Image));

            // Match the real swipe: selection drops, VM unloads, but the old pane
            // is still visible until the animation completes.
            ZenithMotion.SetSelectedPage(view, true);
            ZenithMotion.SetSelectedPage(view, false);
            item.UnloadImage();
            Assert.True(view.IsEffectivelyVisible);
            view.InvalidateMeasure();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(item.HasImageRequest);
            // A rapid reversal can happen while the pane is still visible.
            ZenithMotion.SetSelectedPage(view, true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(item.HasImageRequest);
        }
        finally { window.Close(); }
    }
    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(11)]
    [InlineData(17)]
    [InlineData(100)]
    public void AnimatedGallerySamplingNeverAllocatesMoreThanSixFrames(int frames)
    {
        var step = ModrinthGalleryItem.GalleryFrameStep(frames);
        Assert.InRange((frames - 1) / step + 1, 1, 6);
    }
}