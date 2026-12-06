using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ZenithLauncher.Views.Catalog;

public partial class ProjectDescriptionTab : UserControl
{
    public ProjectDescriptionTab()
    {
        InitializeComponent();
    }

    private void OnAuthorTapped(object? sender, RoutedEventArgs e)
    {
        CatalogViewHelper.OpenAuthorProfile(DataContext, sender);
    }
}
