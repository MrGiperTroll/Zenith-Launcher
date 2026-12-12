using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Logs;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Views.Components;

public partial class GameConsoleDrawerControl : UserControl
{
    private const double BottomThresholdPx = 24.0;

    private ConsoleViewModel? _boundConsole;
    private ScrollViewer? _scrollViewer;
    private bool _isAutoScrolling;
    private bool _pausedByUserScroll;

    public GameConsoleDrawerControl()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SubscribeConsole();
        AttachedToVisualTree += (_, _) => SubscribeConsole();
        DetachedFromVisualTree += (_, _) =>
        {
            DetachScrollViewer();
            UnsubscribeConsole();
        };
        ConsoleListBox.TemplateApplied += (_, _) => AttachScrollViewer();
        ConsoleListBox.Loaded += (_, _) => AttachScrollViewer();
    }

    private void SubscribeConsole()
    {
        UnsubscribeConsole();
        if (DataContext is MainWindowViewModel mainVm)
        {
            _boundConsole = mainVm.Console;
            _pausedByUserScroll = false;
            _boundConsole.ConsoleLinesAppended += OnConsoleLinesAppended;
        }
    }

    private void UnsubscribeConsole()
    {
        if (_boundConsole != null)
        {
            _boundConsole.ConsoleLinesAppended -= OnConsoleLinesAppended;
            _boundConsole = null;
        }
    }

    private void AttachScrollViewer()
    {
        var sv = ConsoleListBox.Scroll as ScrollViewer;
        if (ReferenceEquals(_scrollViewer, sv))
            return;

        DetachScrollViewer();
        _scrollViewer = sv;
        if (_scrollViewer != null)
            _scrollViewer.ScrollChanged += OnConsoleScrollChanged;
    }

    private void DetachScrollViewer()
    {
        if (_scrollViewer != null)
        {
            _scrollViewer.ScrollChanged -= OnConsoleScrollChanged;
            _scrollViewer = null;
        }
    }

    private void OnConsoleScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_isAutoScrolling || _scrollViewer == null)
            return;

        if (Math.Abs(e.OffsetDelta.Y) < 0.5)
            return;

        double maxOffsetY = Math.Max(0, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height);
        bool isAtBottom = maxOffsetY <= 1.0 || (_scrollViewer.Offset.Y >= maxOffsetY - BottomThresholdPx);
        _pausedByUserScroll = !isAtBottom;
    }

    private void OnConsoleLinesAppended()
    {
        if (_boundConsole == null || _pausedByUserScroll)
            return;

        Dispatcher.UIThread.Post(ScrollToEnd, DispatcherPriority.Background);
    }

    private void ScrollToEnd()
    {
        if (_boundConsole == null || _boundConsole.ConsoleLogLines.Count == 0)
            return;

        AttachScrollViewer();
        _isAutoScrolling = true;
        try
        {
            if (_scrollViewer != null)
                _scrollViewer.ScrollToEnd();
            else
                ConsoleListBox.ScrollIntoView(_boundConsole.ConsoleLogLines[^1]);
        }
        finally
        {
            _isAutoScrolling = false;
        }
    }

    private async void OnConsoleListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;

        var selected = ConsoleListBox.SelectedItems?.OfType<LogLineItem>().ToList();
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
            else if (_boundConsole != null)
            {
                var selectedSet = new HashSet<LogLineItem>(selected);
                text = string.Join(
                    Environment.NewLine,
                    _boundConsole.ConsoleLogLines.Where(selectedSet.Contains).Select(l => l.Text));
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
            LauncherLog.Warn($"[Console] Failed to copy selected console lines: {ex.Message}");
        }
    }
}
