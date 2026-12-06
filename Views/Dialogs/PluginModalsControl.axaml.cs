using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Collections.Generic;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Views.Dialogs;

public partial class PluginModalsControl : UserControl
{
    private readonly HashSet<ScrollViewer> _attachedSmoothScrolls = new();

    public PluginModalsControl()
    {
        InitializeComponent();
    }

    private void OnSmoothScrollLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not ScrollViewer sv || !_attachedSmoothScrolls.Add(sv)) return;
        SmoothScrollBehavior.Attach(sv, wheelStep: 42.0, damping: 16.0);
    }
}
