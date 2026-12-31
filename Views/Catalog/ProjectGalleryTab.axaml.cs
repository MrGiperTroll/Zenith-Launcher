using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ZenithLauncher.Models;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Views.Catalog;

public partial class ProjectGalleryTab : UserControl
{
    private const double ViewportPreloadMargin = 240.0;
    private const int FallbackInitialBatchSize = 6;

    private ScrollViewer? _scrollViewer;

    public ProjectGalleryTab()
    {
        InitializeComponent();
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
        PropertyChanged += OnControlPropertyChanged;
        LayoutUpdated += OnGalleryLayoutUpdated;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        AttachScrollViewer();
        LoadVisibleGalleryItems();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        DetachScrollViewer();
    }

    private void OnControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if ((e.Property == IsVisibleProperty || e.Property == ZenithMotion.SelectedPageProperty) && IsVisible)
        {
            AttachScrollViewer();
            LoadVisibleGalleryItems();
        }
    }

    private void OnGalleryLayoutUpdated(object? sender, EventArgs e)
    {
        if (IsVisible)
            LoadVisibleGalleryItems();
    }

    private void OnParentScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (IsVisible)
            LoadVisibleGalleryItems();
    }

    private void AttachScrollViewer()
    {
        var found = this.FindAncestorOfType<ScrollViewer>();
        if (ReferenceEquals(found, _scrollViewer)) return;
        DetachScrollViewer();
        _scrollViewer = found;
        if (_scrollViewer != null)
            _scrollViewer.ScrollChanged += OnParentScrollChanged;
    }

    private void DetachScrollViewer()
    {
        if (_scrollViewer != null)
        {
            _scrollViewer.ScrollChanged -= OnParentScrollChanged;
            _scrollViewer = null;
        }
    }

    private void LoadVisibleGalleryItems()
    {
        if (!IsEffectivelyVisible || GalleryItemsControl == null) return;
        // The outgoing page remains visibly drawn during a swipe after its VM unloads images.
        // Never treat that transition layout as a new request. A standalone, unbound gallery
        // still uses normal visibility.
        if (IsSet(ZenithMotion.SelectedPageProperty) && !ZenithMotion.GetSelectedPage(this)) return;

        var items = GalleryItemsControl.ItemsView;
        if (items.Count == 0) return;

        var scrollViewer = _scrollViewer ?? this.FindAncestorOfType<ScrollViewer>();
        var viewportHeight = scrollViewer?.Bounds.Height ?? 0;
        bool useViewport = scrollViewer != null && viewportHeight > 0;

        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is not ModrinthGalleryItem galleryItem) continue;
            if (galleryItem.HasImage || galleryItem.HasImageRequest) continue;

            if (!useViewport)
            {
                if (i < FallbackInitialBatchSize)
                    galleryItem.LoadImage();
                continue;
            }

            var container = GalleryItemsControl.ContainerFromIndex(i);
            if (container == null || container.Bounds.Height <= 0)
            {
                if (i < FallbackInitialBatchSize)
                    galleryItem.LoadImage();
                continue;
            }

            var topLeft = container.TranslatePoint(new Point(0, 0), scrollViewer!);
            if (topLeft == null) continue;

            double top = topLeft.Value.Y;
            double bottom = top + container.Bounds.Height;
            if (bottom >= -ViewportPreloadMargin && top <= viewportHeight + ViewportPreloadMargin)
                galleryItem.LoadImage();
        }
    }

    private Button? _openingCard;

    internal void RestoreGalleryFocus()
    {
        _openingCard?.Focus();
        _openingCard = null;
    }

    private void OnGalleryItemClick(object? sender, RoutedEventArgs e)
    {
        _openingCard = sender as Button;
        CatalogViewHelper.OpenGalleryModal(DataContext, sender);
    }
}
