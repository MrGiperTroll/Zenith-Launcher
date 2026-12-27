using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Dialogs;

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

    private void OnFontFlyoutOpening(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.AddLanguageVm.RefreshFontOptions();
    }

    private void OnFontOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: FontPickerOption option } &&
            DataContext is MainWindowViewModel vm)
        {
            ModalFontDropdownBtn.Flyout?.Hide();
            vm.AddLanguageVm.SelectFontStyleCommand.Execute(option);
        }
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
