using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Instances;

public partial class InstanceLogsTab : UserControl
{
    private readonly bool _followBottom = true;
    private EditInstanceViewModel? _boundVm;

    public InstanceLogsTab()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => SubscribeVm();
        DetachedFromVisualTree += (_, _) => UnsubscribeVm();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        SubscribeVm();
    }

    private void SubscribeVm()
    {
        UnsubscribeVm();
        if (DataContext is EditInstanceViewModel vm)
        {
            _boundVm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
        }
    }

    private void UnsubscribeVm()
    {
        if (_boundVm != null)
        {
            _boundVm.PropertyChanged -= OnVmPropertyChanged;
            _boundVm = null;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditInstanceViewModel.LogText))
        {
            if (_followBottom && LogTextBox != null)
            {
                Dispatcher.UIThread.Post(() => ScrollToEnd());
            }
        }
    }

    private void ScrollToEnd()
    {
        if (LogTextBox?.Text != null)
        {
            LogTextBox.CaretIndex = LogTextBox.Text.Length;
        }
    }

    private void OnLogSourceOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string src } && DataContext is EditInstanceViewModel vm)
        {
            vm.SelectLogSourceCommand.Execute(src);
            LogSourceDropdownBtn.Flyout?.Hide();
        }
    }
}
