using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.Views.Dialogs;

public partial class FirstRunSetup : UserControl
{
    private int _tab;

    public FirstRunSetup() => InitializeComponent();

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (StartupMark.AllowsSystemMotion())
            ZenithMotion.SetModalOpen(Backdrop, true);
        else
            Backdrop.IsVisible = true;
        AppearanceTab.Focus();
    }

    private void SelectTab(object? sender, RoutedEventArgs e)
    {
        Button[] tabs = [AppearanceTab, LauncherTab, PluginsTab];
        StackPanel[] pages = [Appearance, Launcher, Plugins];
        int index = Array.IndexOf(tabs, sender as Button);
        if (index < 0 || index == _tab) return;
        tabs[_tab].Classes.Remove("active");
        pages[_tab].IsVisible = false;
        tabs[index].Classes.Add("active");
        pages[index].IsVisible = true;
        Body.Offset = Vector.Zero;
        if (StartupMark.AllowsSystemMotion())
            ZenithMotion.AnimateDirectionalTab(pages[index], Math.Sign(index - _tab));
        _tab = index;
    }

    private void OnLanguageFlyoutOpening(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) vm.LauncherSettingsVm.RefreshLanguageOptions();
    }

    private void OnLanguageOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LanguageDropdownItem item } && DataContext is MainWindowViewModel vm)
        {
            vm.LauncherSettingsVm.SelectLanguageOptionCommand.Execute(item);
            LanguageDropdownBtn.Flyout?.Hide();
        }
    }

    private void OnSetupKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || DataContext is not MainWindowViewModel { IsSetupBusy: false } vm) return;
        e.Handled = true;
        vm.SkipSetupCommand.Execute(null);
    }
}
