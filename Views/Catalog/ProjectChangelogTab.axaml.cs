using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ZenithLauncher.Views.Catalog;

public partial class ProjectChangelogTab : UserControl
{
    public ProjectChangelogTab()
    {
        InitializeComponent();
    }

    private void OnVersionRowTapped(object? sender, RoutedEventArgs e)
    {
        CatalogViewHelper.OpenVersionDetail(DataContext, sender);
    }

    private void OnAuthorTapped(object? sender, RoutedEventArgs e)
    {
        CatalogViewHelper.OpenAuthorProfile(DataContext, sender);
    }

    private void OnDownloadVersionClicked(object? sender, RoutedEventArgs e)
    {
        CatalogViewHelper.DownloadVersion(DataContext, sender);
    }
}
