using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views;

public partial class FileListView : UserControl
{
    public FileListView()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(EntryList, wheelStep: 82.0, damping: 14.0);
        SmoothScrollBehavior.Attach(GalleryList, wheelStep: 82.0, damping: 14.0);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
    }

    public void FocusSearch() => SearchBox?.Focus();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var paths = GetDroppedPaths(e);
        if (DataContext is FileListViewModel vm)
        {
            var (valid, _) = vm.EvaluateDropPaths(paths);
            vm.SetDragState(paths.Count > 0, valid > 0);
            e.DragEffects = valid > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        }
        e.Handled = true;
    }

    private static List<string> GetDroppedPaths(DragEventArgs e)
    {
        var paths = new List<string>();
        if (e.DataTransfer == null) return paths;
        try
        {
            foreach (var p in e.DataTransfer.TryGetFiles() ?? System.Array.Empty<IStorageItem>())
            {
                try { paths.Add(p.TryGetLocalPath() ?? ""); }
                catch { }
            }
        }
        catch { }
        return paths;
    }

    private void OnDragLeave(object? sender, RoutedEventArgs e)
    {
        if (DataContext is FileListViewModel vm)
            vm.SetDragState(false, false);
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not FileListViewModel vm) return;

        var paths = GetDroppedPaths(e);
        vm.SetDragState(false, false);
        paths.RemoveAll(string.IsNullOrEmpty);
        if (paths.Count > 0)
            vm.ImportPaths(paths);
        e.Handled = true;
    }

    private void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: Models.InstanceFileEntry entry } && DataContext is FileListViewModel vm)
        {
            if (vm.IsGalleryMode)
                vm.OpenLightboxCommand.Execute(entry);
            else
                vm.ShowDetailsCommand.Execute(entry);
        }
        e.Handled = true;
    }

    private void OnGalleryItemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: Models.InstanceFileEntry entry } && DataContext is FileListViewModel vm)
            vm.OpenLightboxCommand.Execute(entry);
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is FileListViewModel { IsLightboxOpen: true } vm)
        {
            if (e.Key == Key.Escape)
            {
                vm.CloseLightboxCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Left)
            {
                vm.PrevLightboxCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Right)
            {
                vm.NextLightboxCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private void OnSortOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string option } && DataContext is FileListViewModel vm)
        {
            vm.SelectSortCommand.Execute(option);
            SortDropdownBtn.Flyout?.Hide();
        }
    }

    private void OnMoreActionClicked(object? sender, RoutedEventArgs e)
    {
        // Defer hiding the Flyout until after Button.OnClick() finishes invoking Command.Execute().
        // Calling Flyout.Hide() synchronously inside Click detaches the Flyout content from the visual tree,
        // clearing inherited DataContext (and therefore Command) before Command.Execute() runs.
        Dispatcher.UIThread.Post(() => MoreActionsBtn.Flyout?.Hide(), DispatcherPriority.Background);
    }
}
