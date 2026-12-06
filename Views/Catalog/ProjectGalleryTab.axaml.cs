using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ZenithLauncher.Views.Catalog;

public partial class ProjectGalleryTab : UserControl
{
    public ProjectGalleryTab()
    {
        InitializeComponent();
    }

    private void OnGalleryItemTapped(object? sender, RoutedEventArgs e)
    {
        CatalogViewHelper.OpenGalleryModal(DataContext, sender);
    }
}
