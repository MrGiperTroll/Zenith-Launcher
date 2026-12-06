using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ZenithLauncher.Views.Catalog;

public partial class ProjectVersionDetailControl : UserControl
{
    public ProjectVersionDetailControl()
    {
        InitializeComponent();
    }

    private void OnCopyMavenClicked(object? sender, RoutedEventArgs e)
    {
        var ver = CatalogViewHelper.GetActiveDetailVersion(DataContext);
        if (ver != null && !string.IsNullOrEmpty(ver.MavenCoordinates))
            _ = CatalogViewHelper.CopyTextToClipboardAsync(this, ver.MavenCoordinates);
    }

    private void OnCopyVersionIdClicked(object? sender, RoutedEventArgs e)
    {
        var ver = CatalogViewHelper.GetActiveDetailVersion(DataContext);
        if (ver != null && !string.IsNullOrEmpty(ver.Id))
            _ = CatalogViewHelper.CopyTextToClipboardAsync(this, ver.Id);
    }

    private void OnCopyGradleClicked(object? sender, RoutedEventArgs e)
    {
        var ver = CatalogViewHelper.GetActiveDetailVersion(DataContext);
        if (ver != null && !string.IsNullOrEmpty(ver.GradleSnippet))
            _ = CatalogViewHelper.CopyTextToClipboardAsync(this, ver.GradleSnippet);
    }
}
