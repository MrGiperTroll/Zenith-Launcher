using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.Views.Settings;

public partial class SettingsAppearanceTab : UserControl
{
    public SettingsAppearanceTab()
    {
        InitializeComponent();
    }

    private void OnScaleSliderPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (DataContext is LauncherSettingsViewModel vm)
        {
            vm.CommitLauncherScale();
        }
    }

    private void OnScaleSliderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (DataContext is LauncherSettingsViewModel vm)
        {
            vm.CommitLauncherScale();
        }
    }

    private void OnScaleSliderKeyUp(object? sender, KeyEventArgs e)
    {
        if (DataContext is LauncherSettingsViewModel vm)
        {
            vm.CommitLauncherScale();
        }
    }

    private void OnScaleInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (DataContext is LauncherSettingsViewModel vm && sender is TextBox tb)
            {
                vm.ApplyScalePercentInput(tb.Text);
            }
            TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (DataContext is LauncherSettingsViewModel vm)
            {
                vm.ScalePercentText = Math.Round(vm.PendingLauncherScale * 100).ToString("0");
            }
            TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            e.Handled = true;
        }
    }

    private void OnScaleInputLostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LauncherSettingsViewModel vm && sender is TextBox tb)
        {
            vm.ApplyScalePercentInput(tb.Text);
        }
    }

    private void OnAnimationHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (DataContext is LauncherSettingsViewModel vm)
            vm.ToggleAnimationDetailsCommand.Execute(null);

        e.Handled = true;
    }

    private void OnLanguageFlyoutOpening(object? sender, EventArgs e)
    {
        if (DataContext is LauncherSettingsViewModel vm)
            vm.RefreshLanguageOptions();
    }

    private void OnLanguageOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LanguageDropdownItem item } &&
            DataContext is LauncherSettingsViewModel vm)
        {
            vm.SelectLanguageOptionCommand.Execute(item);
            LanguageDropdownBtn.Flyout?.Hide();
        }
    }
}
