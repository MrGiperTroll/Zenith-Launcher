using Avalonia.Controls;
using Avalonia.Input;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.Views.Settings;

public partial class SettingsPluginsTab : UserControl
{
    public SettingsPluginsTab()
    {
        InitializeComponent();
    }

    private void OnPluginCardHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (sender is Control { DataContext: PluginEntryViewModel plugin })
            plugin.ToggleExpandCommand.Execute(null);

        e.Handled = true;
    }
}
