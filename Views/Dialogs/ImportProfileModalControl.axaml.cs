using Avalonia.Controls;
using Avalonia.Interactivity;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Dialogs;

public partial class ImportProfileModalControl : UserControl
{
    public ImportProfileModalControl() => InitializeComponent();

    private void OnImportGroupOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is Button btn)
        {
            vm.InstancesManager.PickImportGroupCommand.Execute(btn.Tag as string ?? "");
        }
        this.FindControl<Button>("ImportGroupFlyoutBtn")?.Flyout?.Hide();
    }
}
