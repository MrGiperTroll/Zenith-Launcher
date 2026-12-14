using Avalonia.Controls;
using Avalonia.Interactivity;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Catalog;

public partial class ProjectVersionsFilterBar : UserControl
{
    public ProjectVersionsFilterBar()
    {
        InitializeComponent();
    }

    private void OnPlatformOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string platform } && DataContext is ModpacksBrowserViewModel vm)
        {
            vm.SelectFilterPlatform(platform);
            PlatformDropdownBtn.Flyout?.Hide();
        }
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
