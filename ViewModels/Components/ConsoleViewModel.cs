using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services.Logs;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels.Components;

public partial class ConsoleViewModel : ViewModelBase
{
    public const int MaxConsoleLines = IncrementalLogReader.DefaultMaxBufferLines;

    private readonly ConcurrentQueue<string> _consolePending = new();
    private readonly DispatcherTimer _consoleFlushTimer;
    private int _flushScheduled;

    public ObservableCollection<LogLineItem> ConsoleLogLines { get; } = new();

    public event Action? ConsoleLinesAppended;

    public string ConsoleLogs
    {
        get => ConsoleLogLines.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, ConsoleLogLines.Select(l => l.Text));
        set
        {
            ConsoleLogLines.Clear();
            if (!string.IsNullOrEmpty(value))
            {
                var lines = value.Replace("\r\n", "\n").Split('\n');
                int startIdx = Math.Max(0, lines.Length - MaxConsoleLines);
                for (int i = startIdx; i < lines.Length; i++)
                    ConsoleLogLines.Add(LogLineItem.Parse(lines[i]));
            }
            OnPropertyChanged(nameof(ConsoleLogs));
        }
    }

    [ObservableProperty]
    private bool _isConsoleDialogOpen;

    public Func<bool>? HasActiveProcesses { get; set; }

    public ConsoleViewModel()
    {
        _consoleFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _consoleFlushTimer.Tick += (_, _) => FlushConsolePending();
    }

    public void AppendLog(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        _consolePending.Enqueue(line);
        if (System.Threading.Interlocked.Exchange(ref _flushScheduled, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_consolePending.IsEmpty && !_consoleFlushTimer.IsEnabled)
                    _consoleFlushTimer.Start();
            });
        }
    }

    public void FlushConsolePending()
    {
        if (_consolePending.IsEmpty)
        {
            System.Threading.Interlocked.Exchange(ref _flushScheduled, 0);
            if (_consolePending.IsEmpty)
            {
                _consoleFlushTimer.Stop();
                return;
            }
        }

        var batch = new List<LogLineItem>();
        while (_consolePending.TryDequeue(out var line))
            batch.Add(LogLineItem.Parse(line));

        if (batch.Count > 0)
        {
            int overflow = (ConsoleLogLines.Count + batch.Count) - MaxConsoleLines;
            if (overflow > 0)
            {
                if (overflow >= ConsoleLogLines.Count)
                {
                    ConsoleLogLines.Clear();
                    int startIdx = Math.Max(0, batch.Count - MaxConsoleLines);
                    for (int i = startIdx; i < batch.Count; i++)
                        ConsoleLogLines.Add(batch[i]);
                }
                else
                {
                    for (int i = 0; i < overflow; i++)
                        ConsoleLogLines.RemoveAt(0);
                    for (int i = 0; i < batch.Count; i++)
                        ConsoleLogLines.Add(batch[i]);
                }
            }
            else
            {
                for (int i = 0; i < batch.Count; i++)
                    ConsoleLogLines.Add(batch[i]);
            }

            ConsoleLinesAppended?.Invoke();
        }

        System.Threading.Interlocked.Exchange(ref _flushScheduled, 0);
        if (_consolePending.IsEmpty)
        {
            _consoleFlushTimer.Stop();
        }
        else if (!_consoleFlushTimer.IsEnabled)
        {
            _consoleFlushTimer.Start();
        }
    }

    public void ClearLogs()
    {
        _consoleFlushTimer.Stop();
        System.Threading.Interlocked.Exchange(ref _flushScheduled, 0);
        ConsoleLogLines.Clear();
        while (_consolePending.TryDequeue(out _)) { }
        OnPropertyChanged(nameof(ConsoleLogs));
    }

    [RelayCommand]
    public void ClearConsoleLogs() => ClearLogs();

    [RelayCommand]
    public void OpenConsoleDialog() => IsConsoleDialogOpen = true;

    [RelayCommand]
    public void CloseConsoleDialog()
    {
        IsConsoleDialogOpen = false;
    }

    [RelayCommand]
    public async Task CopyConsoleLogsAsync()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
        {
            var clipboard = Avalonia.Controls.TopLevel.GetTopLevel(window)?.Clipboard;
            if (clipboard != null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(ConsoleLogs));
                await clipboard.SetDataAsync(transfer);
            }
        }
    }
}
