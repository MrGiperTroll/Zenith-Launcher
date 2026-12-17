using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Instances;

public partial class InstanceOverviewTab : UserControl
{
    public InstanceOverviewTab()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(OverviewScroll, wheelStep: 78.0, damping: 16.0);
    }

    private void OnTitleDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is TextBox tb)
        {
            e.Handled = true;
            tb.Focus();
            Dispatcher.UIThread.Post(() => tb.SelectAll());
        }
    }

    private async void OnInstanceNameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not EditInstanceViewModel vm) return;
        try
        {
            await vm.SaveInstanceNameAsync();
        }
        catch (System.Exception ex)
        {
            Services.LauncherLog.Error("Failed to save instance name on focus lost", ex);
        }
    }
}
