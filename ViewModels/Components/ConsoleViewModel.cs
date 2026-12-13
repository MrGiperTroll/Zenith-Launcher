using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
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

    internal const int BatchSize = 128;
    private readonly Queue<string> _consolePending = new(MaxConsoleLines);
    internal int PendingCount { get { lock (_consolePending) return _consolePending.Count; } }
    private readonly DispatcherTimer _consoleFlushTimer;
    private bool _flushScheduled;

    private readonly LogRing _lines = new();
    public IReadOnlyList<LogLineItem> ConsoleLogLines => _lines;

    public event Action? ConsoleLinesAppended;

    public string ConsoleLogs
    {
        get => ConsoleLogLines.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, ConsoleLogLines.Select(l => l.Text));
        set
        {
            ClearLogs();
            if (!string.IsNullOrEmpty(value))
            {
                var lines = value.Replace("\r\n", "\n").Split('\n');
                int startIdx = Math.Max(0, lines.Length - MaxConsoleLines);
                for (int i = startIdx; i < lines.Length; i++)
                    _lines.Append(LogLineItem.Parse(lines[i]));
                _lines.Publish();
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
        lock (_consolePending)
        {
            if (_consolePending.Count == MaxConsoleLines) _consolePending.Dequeue();
            _consolePending.Enqueue(line);
            if (_flushScheduled) return;
            _flushScheduled = true;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (PendingCount > 0 && !_consoleFlushTimer.IsEnabled) _consoleFlushTimer.Start();
        });
    }

    public void FlushConsolePending()
    {
        string[] batch;
        lock (_consolePending)
        {
            batch = new string[Math.Min(BatchSize, _consolePending.Count)];
            for (int i = 0; i < batch.Length; i++) batch[i] = _consolePending.Dequeue();
            _flushScheduled = _consolePending.Count > 0;
            if (!_flushScheduled) _consoleFlushTimer.Stop();
        }
        if (batch.Length == 0) return;
        foreach (var line in batch) _lines.Append(LogLineItem.Parse(line));
        _lines.Publish();
        ConsoleLinesAppended?.Invoke();
    }

    public void ClearLogs()
    {
        _consoleFlushTimer.Stop();
        lock (_consolePending)
        {
            _consolePending.Clear();
            _flushScheduled = false;
        }
        _lines.Clear();
        OnPropertyChanged(nameof(ConsoleLogs));
    }

    // IList lets Avalonia index the ring directly instead of copying the enumerable on every batch.
    private sealed class LogRing : IReadOnlyList<LogLineItem>, IList, INotifyCollectionChanged
    {
        private readonly LogLineItem[] _items = new LogLineItem[MaxConsoleLines];
        private int _start;
        public int Count { get; private set; }
        public LogLineItem this[int i] => (uint)i < (uint)Count
            ? _items[(_start + i) % MaxConsoleLines] : throw new ArgumentOutOfRangeException(nameof(i));
        public void Append(LogLineItem item)
        {
            _items[(_start + Count) % MaxConsoleLines] = item;
            if (Count == MaxConsoleLines) _start = (_start + 1) % MaxConsoleLines;
            else Count++;
        }
        public event NotifyCollectionChangedEventHandler? CollectionChanged;
        public void Publish() => CollectionChanged?.Invoke(this, new(NotifyCollectionChangedAction.Reset));
        public void Clear()
        {
            Array.Clear(_items);
            _start = Count = 0;
            Publish();
        }
        public IEnumerator<LogLineItem> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        int IList.IndexOf(object? item)
        {
            for (int i = 0; i < Count; i++) if (Equals(this[i], item)) return i;
            return -1;
        }
        bool IList.Contains(object? item) => ((IList)this).IndexOf(item) >= 0;
        void ICollection.CopyTo(Array array, int index)
        {
            foreach (var line in this) array.SetValue(line, index++);
        }
        bool ICollection.IsSynchronized => false;
        object ICollection.SyncRoot => this;
        bool IList.IsReadOnly => true;
        bool IList.IsFixedSize => false;
        object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
        int IList.Add(object? value) => throw new NotSupportedException();
        void IList.Clear() => throw new NotSupportedException();
        void IList.Insert(int index, object? value) => throw new NotSupportedException();
        void IList.Remove(object? value) => throw new NotSupportedException();
        void IList.RemoveAt(int index) => throw new NotSupportedException();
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
