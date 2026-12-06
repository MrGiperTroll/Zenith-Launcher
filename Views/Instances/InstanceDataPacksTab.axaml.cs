using Avalonia.Controls;
using Avalonia.Interactivity;
using ZenithLauncher.Models;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Instances;

public partial class InstanceDataPacksTab : UserControl
{
    public InstanceDataPacksTab()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(DataPacksList, wheelStep: 82.0, damping: 14.0);
    }

    private void OnDataPackWorldOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: InstanceFileEntry worldEntry } && DataContext is EditInstanceViewModel vm)
        {
            vm.SelectWorldEntryCommand.Execute(worldEntry);
            DataPackWorldDropdownBtn.Flyout?.Hide();
        }
        else if (sender is Button { DataContext: string world } && DataContext is EditInstanceViewModel vmStr)
        {
            vmStr.SelectWorldCommand.Execute(world);
            DataPackWorldDropdownBtn.Flyout?.Hide();
        }
    }
}
