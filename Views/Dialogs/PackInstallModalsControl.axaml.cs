using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Dialogs;

public partial class PackInstallModalsControl : UserControl
{
    public PackInstallModalsControl()
    {
        InitializeComponent();
        ManualDropOverlay.AddHandler(DragDrop.DragOverEvent, OnManualDragOver);
        ManualDropOverlay.AddHandler(DragDrop.DragLeaveEvent, OnManualDragLeave);
        ManualDropOverlay.AddHandler(DragDrop.DropEvent, OnManualDrop);
    }

    private void OnManualDragOver(object? sender, DragEventArgs e)
    {
        var files = ExtractPaths(e);
        if (DataContext is MainWindowViewModel vm)
            vm.PackPrompts.IsManualDragOver = files.Count > 0;
        e.DragEffects = files.Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnManualDragLeave(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.PackPrompts.IsManualDragOver = false;
    }

    private void OnManualDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        vm.PackPrompts.IsManualDragOver = false;
        var paths = ExtractPaths(e);
        if (paths.Count > 0)
            vm.PackPrompts.ApplyDroppedFiles(paths);
        e.Handled = true;
    }

    private static List<string> ExtractPaths(DragEventArgs e)
    {
        var paths = new List<string>();
        if (e.DataTransfer == null) return paths;
        try
        {
            foreach (var item in e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>())
            {
                var local = item.TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(local))
                    paths.Add(local);
            }
        }
        catch { }
        return paths;
    }
}
