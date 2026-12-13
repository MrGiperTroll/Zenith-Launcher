using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.Services.Logs;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Logs tab presentation, filter inputs, clipboard export and polling lifecycle.
/// </summary>
public partial class EditInstanceViewModel
{
    public const int MaxLogBufferLines = InstanceLogSession.MaxLogBufferLines;
    private readonly InstanceLogSession _logs;

    public ObservableCollection<LogLineItem> FilteredLogLines { get; } = new();

    public event Action? LogLinesAppended;

    [ObservableProperty]
    private bool _logHasContent;

    [ObservableProperty]
    private bool _logsFollowOutput = true;

    [ObservableProperty]
    private bool _logsWrapLines;

    [ObservableProperty]
    private bool _logsShowSystemMessages = true;

    [ObservableProperty]
    private bool _logsFullJava;

    partial void OnLogsFollowOutputChanged(bool value)
    {
        if (value)
            LogLinesAppended?.Invoke();
        ScheduleSettingsSave();
    }

    partial void OnLogsWrapLinesChanged(bool value)
    {
        OnPropertyChanged(nameof(LogTextWrapping));
        ScheduleSettingsSave();
    }

    partial void OnLogsShowSystemMessagesChanged(bool value)
    {
        RebuildFilteredLogLines();
        ScheduleSettingsSave();
    }

    partial void OnLogsFullJavaChanged(bool value)
    {
        _logs.ResetLogReadOffset();
        RefreshLogs();
        ScheduleSettingsSave();
    }

    [ObservableProperty]
    private string _logSearchQuery = "";

    partial void OnLogSearchQueryChanged(string value) => RebuildFilteredLogLines();

    [ObservableProperty]
    private string _logFilterLevel = "All";

    partial void OnLogFilterLevelChanged(string value)
    {
        RebuildFilteredLogLines();
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterError));
        OnPropertyChanged(nameof(IsFilterWarn));
        OnPropertyChanged(nameof(IsFilterInfo));
    }

    public bool IsFilterAll => LogFilterLevel == "All";
    public bool IsFilterError => LogFilterLevel == "Error";
    public bool IsFilterWarn => LogFilterLevel == "Warn";
    public bool IsFilterInfo => LogFilterLevel == "Info";

    [RelayCommand]
    public void SelectLogFilter(string level)
    {
        LogFilterLevel = level;
    }

    public ObservableCollection<string> LogSources { get; } = new() { "Live Log", "latest.log" };

    [ObservableProperty]
    private string _selectedLogSource = "Live Log";

    partial void OnSelectedLogSourceChanged(string value)
    {
        _logs.ResetLogState();
        RefreshLogs();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogExpandText))]
    private bool _isLogExpanded;

    public string LogExpandText => IsLogExpanded ? L10n.T("logs_collapse") : L10n.T("logs_expand");

    [RelayCommand]
    public void ToggleLogExpand()
    {
        IsLogExpanded = !IsLogExpanded;
    }

    public Avalonia.Media.TextWrapping LogTextWrapping =>
        LogsWrapLines ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap;

    internal string LogFilePath => _logs.LogFilePath;

    private void OnLogTimerTick(object? sender, EventArgs e) => RefreshLogs();

    private void RefreshLogs() => _ = RefreshLogsAsync();

    internal Task RefreshLogsAsync(bool ignoreTabCheck = false)
    {
        if (!ignoreTabCheck && SelectedTab != "Logs")
            return Task.CompletedTask;

        return _logs.RefreshAsync(SelectedLogSource == "Live Log", LogsFullJava);
    }

    private void RebuildFilteredLogLines() =>
        _logs.Filter(LogSearchQuery, LogFilterLevel, LogsShowSystemMessages);

    public string GetFilteredLogTextSnapshot()
    {
        if (FilteredLogLines.Count == 0)
            return string.Empty;

        return string.Join(Environment.NewLine, FilteredLogLines.Select(l => l.Text));
    }

    [RelayCommand]
    public void ClearLogs() => _logs.ClearLogs();

    [RelayCommand]
    private void OpenLogFile() => _logs.OpenLogFile(SelectedLogSource == "Live Log");

    private static async Task CopyTextToClipboardAsync(string text)
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
        {
            var clipboard = Avalonia.Controls.TopLevel.GetTopLevel(window)?.Clipboard;
            if (clipboard != null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(text));
                await clipboard.SetDataAsync(transfer);
            }
        }
    }

    [RelayCommand]
    private async Task CopyLogsAsync()
    {
        await CopyTextToClipboardAsync(GetFilteredLogTextSnapshot());
    }

    [RelayCommand]
    private void SelectLogSource(string? source)
    {
        if (!string.IsNullOrWhiteSpace(source))
            SelectedLogSource = source;
    }

    [RelayCommand]
    private void ClearLogSearch() => LogSearchQuery = string.Empty;
}
