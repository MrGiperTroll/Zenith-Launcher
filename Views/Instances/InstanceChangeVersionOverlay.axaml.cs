using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Instances;

public partial class InstanceChangeVersionOverlay : UserControl
{
    private readonly HashSet<ScrollViewer> _attachedSmoothScrolls = new();

    public InstanceChangeVersionOverlay()
    {
        InitializeComponent();
    }

    private void OnSmoothScrollLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer sv && _attachedSmoothScrolls.Add(sv))
            SmoothScrollBehavior.Attach(sv, wheelStep: 42.0, damping: 16.0);
    }

    private void OnLoaderVersionFlyoutOpening(object? sender, EventArgs e)
    {
        var btn = this.FindControl<Button>("LoaderVersionDropdownBtn");
        var root = this.FindControl<Border>("LoaderVersionsFlyoutRoot");
        if (btn != null && root != null && btn.Bounds.Width > 0)
        {
            // Account for FlyoutPresenter Padding (4+4) and BorderThickness (1+1) = 10px
            root.Width = Math.Max(220, btn.Bounds.Width - 10);
        }
    }

    private void OnLoaderVersionOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is EditInstanceViewModel vm && sender is Button { Tag: string version })
            vm.SelectedChangeLoaderVersion = version;

        this.FindControl<Button>("LoaderVersionDropdownBtn")?.Flyout?.Hide();
    }
}
