using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ZenithLauncher.Views.Catalog;

public partial class ProjectHeaderControl : UserControl
{
    public ProjectHeaderControl()
    {
        InitializeComponent();
    }

    private void OnAuthorTapped(object? sender, RoutedEventArgs e)
    {
        CatalogViewHelper.OpenAuthorProfile(DataContext, sender);
    }

    private void OnActionButtonHover(object? sender, PointerEventArgs e)
    {
        CatalogViewHelper.SetInstallButtonHovered(DataContext, isHovered: true);
    }

    private void OnActionButtonHoverOut(object? sender, PointerEventArgs e)
    {
        CatalogViewHelper.SetInstallButtonHovered(DataContext, isHovered: false);
    }
}
