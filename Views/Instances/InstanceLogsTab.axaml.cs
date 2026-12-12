using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Logs;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Instances;

public partial class InstanceLogsTab : UserControl
{
    private const double BottomThresholdPx = 24.0;

    private EditInstanceViewModel? _boundVm;
    private ScrollViewer? _scrollViewer;
    private bool _isAutoScrolling;
    private bool _pausedByUserScroll;

    public InstanceLogsTab()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => SubscribeVm();
        DetachedFromVisualTree += (_, _) =>
        {
            DetachScrollViewer();
            UnsubscribeVm();
        };
        LogListBox.TemplateApplied += OnLogListTemplateApplied;
        LogListBox.Loaded += (_, _) => AttachScrollViewer();
    }

    private void OnLogListTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        AttachScrollViewer();
    }

    private void AttachScrollViewer()
    {
        var sv = LogListBox.Scroll as ScrollViewer;
        if (ReferenceEquals(_scrollViewer, sv))
            return;

        DetachScrollViewer();
        _scrollViewer = sv;
        if (_scrollViewer != null)
            _scrollViewer.ScrollChanged += OnLogScrollChanged;
    }

    private void DetachScrollViewer()
    {
        if (_scrollViewer != null)
        {
            _scrollViewer.ScrollChanged -= OnLogScrollChanged;
            _scrollViewer = null;
        }
    }

    private void OnLogScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_isAutoScrolling || _scrollViewer == null)
            return;

        // Only evaluate manual user scrolling when viewport/offset actually moves
        if (Math.Abs(e.OffsetDelta.Y) < 0.5 && Math.Abs(e.ExtentDelta.Y) < 0.5)
            return;

        double maxOffsetY = Math.Max(0, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height);
        bool isAtBottom = maxOffsetY <= 1.0 || (_scrollViewer.Offset.Y >= maxOffsetY - BottomThresholdPx);

        if (Math.Abs(e.OffsetDelta.Y) >= 0.5)
        {
            _pausedByUserScroll = !isAtBottom;
        }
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
            _pausedByUserScroll = false;
            vm.PropertyChanged += OnVmPropertyChanged;
            vm.LogLinesAppended += OnLogLinesAppended;
        }
    }

    private void UnsubscribeVm()
    {
        if (_boundVm != null)
        {
            _boundVm.PropertyChanged -= OnVmPropertyChanged;
            _boundVm.LogLinesAppended -= OnLogLinesAppended;
            _boundVm = null;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundVm == null)
            return;

        if (e.PropertyName == nameof(EditInstanceViewModel.LogsFollowOutput) && _boundVm.LogsFollowOutput)
        {
            _pausedByUserScroll = false;
            Dispatcher.UIThread.Post(ScrollToEnd, DispatcherPriority.Background);
        }
    }

    private void OnLogLinesAppended()
    {
        if (_boundVm == null || !_boundVm.LogsFollowOutput || _pausedByUserScroll)
            return;

        Dispatcher.UIThread.Post(ScrollToEnd, DispatcherPriority.Background);
    }

    private void ScrollToEnd()
    {
        if (_boundVm == null || _boundVm.FilteredLogLines.Count == 0)
            return;

        AttachScrollViewer();
        _isAutoScrolling = true;
        try
        {
            if (_scrollViewer != null)
            {
                _scrollViewer.ScrollToEnd();
            }
            else
            {
                LogListBox.ScrollIntoView(_boundVm.FilteredLogLines[^1]);
            }
        }
        finally
        {
            _isAutoScrolling = false;
        }
    }

    private async void OnLogListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;

        var selected = LogListBox.SelectedItems?.OfType<LogLineItem>().ToList();
        if (selected == null || selected.Count == 0)
            return;

        e.Handled = true;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard == null)
                return;

            string text;
            if (selected.Count == 1)
            {
                text = selected[0].Text;
            }
            else if (_boundVm != null)
            {
                // Preserve chronological line order even if user selected bottom-to-top
                var selectedSet = new HashSet<LogLineItem>(selected);
                text = string.Join(
                    Environment.NewLine,
                    _boundVm.FilteredLogLines.Where(selectedSet.Contains).Select(l => l.Text));
            }
            else
            {
                text = string.Join(Environment.NewLine, selected.Select(l => l.Text));
            }

            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.CreateText(text));
            await clipboard.SetDataAsync(transfer);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Logs] Failed to copy selected log lines: {ex.Message}");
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
