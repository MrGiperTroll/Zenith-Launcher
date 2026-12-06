using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ZenithLauncher.Views.Catalog;

public partial class ProjectVersionsFilterBar : UserControl
{
    public ProjectVersionsFilterBar()
    {
        InitializeComponent();
    }

    private void OnPageNumberClicked(object? sender, RoutedEventArgs e)
    {
        CatalogViewHelper.GoToVersionPage(DataContext, sender);
    }

    private void OnPrevPageClicked(object? sender, RoutedEventArgs e)
    {
        CatalogViewHelper.PrevVersionPage(DataContext);
    }

    private void OnNextPageClicked(object? sender, RoutedEventArgs e)
    {
        CatalogViewHelper.NextVersionPage(DataContext);
    }
}
