using Avalonia.Controls;
using Avalonia.Input;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.Views.Settings;

public partial class SettingsParticlesCard : UserControl
{
    public SettingsParticlesCard()
    {
        InitializeComponent();
    }

    private void OnParticlesDetailsHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (DataContext is LauncherSettingsViewModel vm)
            vm.ToggleParticlesDetailsCommand.Execute(null);

        e.Handled = true;
    }

    private void OnSnowPhysicsHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (DataContext is LauncherSettingsViewModel vm)
            vm.ToggleSnowPhysicsDetailsCommand.Execute(null);

        e.Handled = true;
    }

    private void OnParticleSliderPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (DataContext is LauncherSettingsViewModel vm)
            vm.CommitParticleSettings();
    }

    private void OnParticleSliderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (DataContext is LauncherSettingsViewModel vm)
            vm.CommitParticleSettings();
    }

    private void OnParticleSliderKeyUp(object? sender, KeyEventArgs e)
    {
        if (DataContext is LauncherSettingsViewModel vm)
            vm.CommitParticleSettings();
    }
}
