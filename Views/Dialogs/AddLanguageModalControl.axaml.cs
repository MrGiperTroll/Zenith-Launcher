using Avalonia.Controls;
using Avalonia.Input;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Dialogs;

public partial class AddLanguageModalControl : UserControl
{
    public AddLanguageModalControl()
    {
        InitializeComponent();
    }

    private void OnBackdropPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.AddLanguageVm.Close();
        e.Handled = true;
    }

    private void OnCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnModalKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is MainWindowViewModel vm && vm.AddLanguageVm.IsOpen)
        {
            vm.AddLanguageVm.Close();
            e.Handled = true;
        }
    }
}
