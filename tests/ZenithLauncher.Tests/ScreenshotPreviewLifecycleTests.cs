using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using SkiaSharp;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public sealed class ScreenshotPreviewLifecycleTests
{
    private sealed class ScreenshotFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ZenithScreenshotTests-" + Guid.NewGuid().ToString("N"));
        public string ImagePath => System.IO.Path.Combine(Path, "preview.png");

        public ScreenshotFolder() => Directory.CreateDirectory(Path);

        public void WritePng(int width = 720, int height = 360)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(SKColors.ForestGreen);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(ImagePath, data.ToArray());
        }

        public FileListViewModel CreateList() => new("Screenshots", Path, false, "", _ => { },
            new[] { ".png" }, kind: InstanceFileKind.Screenshot);

        public void Dispose() => Directory.Delete(Path, true);
    }

    [AvaloniaFact]
    public async Task ScannerOwnsTheDecodedPreviewBeforePublishingTheEntry()
    {
        using var folder = new ScreenshotFolder();
        folder.WritePng();
        using var entry = new InstanceFileEntry { Kind = InstanceFileKind.Screenshot, FullPath = folder.ImagePath };
        await Task.Run(() =>
        {
            ZenithLauncher.Services.ContentMetadataReader.Enrich(entry);
            Assert.True(entry.HasPreview);
        }, TestContext.Current.CancellationToken);
    }

    [AvaloniaFact]
    public async Task RefreshAsync_DecodesPngAt360WithoutJpegOrLockedSource()
    {
        using var folder = new ScreenshotFolder();
        folder.WritePng();
        using var vm = folder.CreateList();

        await vm.RefreshAsync();

        var entry = Assert.Single(vm.Entries);
        Assert.True(entry.HasPreview);
        Assert.Null(entry.PreviewBytes);
        Assert.NotNull(entry.ScreenshotPreview);
        Assert.Equal(360, entry.ScreenshotPreview.PixelSize.Width);
        Assert.Equal(180, entry.ScreenshotPreview.PixelSize.Height);
        File.Delete(folder.ImagePath); // Decode must close its source stream immediately.
        Assert.False(File.Exists(folder.ImagePath));

        vm.Dispose();
        Assert.Null(entry.ScreenshotPreview);
        Assert.False(entry.HasPreview);
    }

    [AvaloniaFact]
    public async Task RefreshAsync_UnchangedKeepsPreview_ReplacementReleasesOldEntry()
    {
        using var folder = new ScreenshotFolder();
        folder.WritePng();
        using var vm = folder.CreateList();
        await vm.RefreshAsync();
        var first = Assert.Single(vm.Entries);
        var preview = first.ScreenshotPreview;

        await vm.RefreshAsync();
        Assert.Same(first, Assert.Single(vm.Entries));
        Assert.Same(preview, first.ScreenshotPreview);

        File.SetLastWriteTimeUtc(folder.ImagePath, File.GetLastWriteTimeUtc(folder.ImagePath).AddMinutes(1));
        await vm.RefreshAsync();
        var replacement = Assert.Single(vm.Entries);
        Assert.NotSame(first, replacement);
        Assert.Null(first.ScreenshotPreview);
        Assert.False(first.HasPreview);
        Assert.NotNull(replacement.ScreenshotPreview);
    }

    [AvaloniaFact]
    public async Task Dispose_DuringBackgroundDecode_DoesNotRepublishEntries()
    {
        using var folder = new ScreenshotFolder();
        folder.WritePng();
        using var vm = folder.CreateList();

        var refresh = vm.RefreshAsync();
        vm.Dispose();
        await refresh;
        await vm.RefreshAsync(); // A queued watcher refresh after close is a no-op too.

        Assert.Empty(vm.Entries);
        Assert.Null(vm.LightboxImage);
    }

    [AvaloniaFact]
    public async Task Lightbox_CloseOrDisposeDuringDecode_DoesNotRestoreImage()
    {
        using var folder = new ScreenshotFolder();
        folder.WritePng();
        using var vm = folder.CreateList();
        await vm.RefreshAsync();
        var entry = Assert.Single(vm.Entries);

        vm.OpenLightbox(entry);
        var closingLoad = vm.LightboxLoadTask;
        vm.CloseLightbox();
        await closingLoad;
        Assert.Null(vm.LightboxImage);
        Assert.Null(vm.CurrentLightboxEntry);
        Assert.False(vm.IsLightboxOpen);

        vm.OpenLightbox(entry);
        var disposingLoad = vm.LightboxLoadTask;
        vm.Dispose();
        await disposingLoad;
        Assert.Null(vm.LightboxImage);
        Assert.Null(vm.CurrentLightboxEntry);
    }

    [AvaloniaFact]
    public async Task Lightbox_RapidNavigation_OnlyPublishesLatestImage()
    {
        using var firstFolder = new ScreenshotFolder();
        using var nextFolder = new ScreenshotFolder();
        firstFolder.WritePng();
        nextFolder.WritePng(height: 180);
        using var vm = firstFolder.CreateList();
        using var first = new InstanceFileEntry { FullPath = firstFolder.ImagePath };
        using var next = new InstanceFileEntry { FullPath = nextFolder.ImagePath };

        vm.OpenLightbox(first);
        var firstLoad = vm.LightboxLoadTask;
        vm.OpenLightbox(next);
        await Task.WhenAll(firstLoad, vm.LightboxLoadTask);

        Assert.Same(next, vm.CurrentLightboxEntry);
        Assert.NotNull(vm.LightboxImage);
        Assert.Equal(480, vm.LightboxImage.PixelSize.Height);
    }

    [AvaloniaFact]
    public async Task RefreshAsync_CorruptPng_LeavesPlaceholder()
    {
        using var folder = new ScreenshotFolder();
        File.WriteAllText(folder.ImagePath, "not a PNG");
        using var vm = folder.CreateList();

        await vm.RefreshAsync();

        var entry = Assert.Single(vm.Entries);
        Assert.False(entry.HasPreview);
        Assert.Null(entry.ScreenshotPreview);
    }
}
