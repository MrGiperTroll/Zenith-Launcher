using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.Views.Catalog;

namespace ZenithLauncher.Views;

public partial class ProjectDetailsView : UserControl
{
    public ProjectDetailsView()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(DetailsScroll, wheelStep: 90.0, damping: 14.0);

        var details = new SwipeTrack(DetailPages);
        details.Entering += _ => DetailsScroll.Offset = Vector.Zero;
        _ = new SwipeTrack(VersionPages);

        GalleryOverlay.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (GalleryOverlay.IsVisible) GalleryClose.Focus();
            else GalleryPanel.RestoreGalleryFocus();
        };
    }

    private void OnGalleryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not ZenithLauncher.ViewModels.ModpacksBrowserViewModel vm || !vm.IsGalleryModalOpen) return;
        vm.CloseGalleryModalCommand.Execute(null);
        e.Handled = true;
    }

    private void OnGalleryViewerPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        CatalogViewHelper.ZoomGalleryModal(DataContext, e);
    }
}
