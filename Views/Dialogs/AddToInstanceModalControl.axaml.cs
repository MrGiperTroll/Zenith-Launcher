using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Collections.Generic;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Dialogs;

namespace ZenithLauncher.Views.Dialogs;

public partial class AddToInstanceModalControl : UserControl
{
    private readonly HashSet<ScrollViewer> _attachedSmoothScrolls = new();

    public AddToInstanceModalControl()
    {
        InitializeComponent();
        _ = new SwipeTrack(TargetPages);
    }

    private void OnSmoothScrollLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not ScrollViewer sv || !_attachedSmoothScrolls.Add(sv)) return;
        SmoothScrollBehavior.Attach(sv, wheelStep: 42.0, damping: 16.0);
    }

    private void OnInstanceTargetCardTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) != null)
        {
            return;
        }
        if (sender is Control { DataContext: InstanceTargetItem item } && item.CanClickButton && !item.IsInstalled)
        {
            item.InstallCommand.Execute(null);
        }
    }

    private void OnWorldTargetCardTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) != null)
        {
            return;
        }
        if (sender is Control { DataContext: WorldTargetItem item } && !item.IsInstalled)
        {
            item.InstallCommand.Execute(null);
        }
    }

    private void OnTargetButtonHover(object? sender, PointerEventArgs e)
    {
        if (sender is Button { DataContext: InstanceTargetItem instItem })
            instItem.IsHovered = true;
        else if (sender is Button { DataContext: WorldTargetItem worldItem })
            worldItem.IsHovered = true;
    }

    private void OnTargetButtonHoverOut(object? sender, PointerEventArgs e)
    {
        if (sender is Button { DataContext: InstanceTargetItem instItem })
            instItem.IsHovered = false;
        else if (sender is Button { DataContext: WorldTargetItem worldItem })
            worldItem.IsHovered = false;
    }

    private void OnAddVersionOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is Button { DataContext: AddVersionOption opt })
        {
            vm.ModpacksBrowser.SelectAddVersionCommand.Execute(opt);
        }
        this.FindControl<Button>("AddVersionFlyoutBtn")?.Flyout?.Hide();
    }

    private void OnAddGroupOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is Button btn)
        {
            vm.ModpacksBrowser.SelectAddGroupCommand.Execute(btn.Tag as string ?? "");
        }
        this.FindControl<Button>("AddGroupFlyoutBtn")?.Flyout?.Hide();
    }

    private void OnCompatibleToggleRowTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<ToggleSwitch>(includeSelf: true) != null)
            return;
        if (DataContext is MainWindowViewModel vm)
            vm.ModpacksBrowser.FilterCompatibleOnly = !vm.ModpacksBrowser.FilterCompatibleOnly;
    }
}
