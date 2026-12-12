using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Logs;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Incremental file-based log tailing, ring-buffered pre-parsed lines, filtering,
/// line wrapping, and clipboard export for the Edit Instance Logs tab.
/// </summary>
public partial class EditInstanceViewModel
{
    public const int MaxLogBufferLines = IncrementalLogReader.DefaultMaxBufferLines;

    private readonly List<LogLineItem> _allLogLines = new();
    private readonly McloGsUploadService _mcloGsUploadService = new();
    private long _lastReadByteOffset;
    private string? _lastReadLogPath;
    private bool _lastLogsFullJava;
    private Task? _inFlightRefreshTask;

    public ObservableCollection<LogLineItem> FilteredLogLines { get; } = new();

    public event Action? LogLinesAppended;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadLogsToMcloGsCommand))]
    private bool _logHasContent;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadLogsToMcloGsCommand))]
    private bool _isUploadingLog;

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
        ResetLogReadOffset();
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
        ResetLogState();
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

    internal string LogFilePath =>
        Path.Combine(ZenithPaths.AppDataDir, "logs", $"instance_{Instance.Id}.log");

    private void OnLogTimerTick(object? sender, EventArgs e) => RefreshLogs();

    private void RefreshLogs() => _ = RefreshLogsAsync();

    private void ResetLogReadOffset()
    {
        _lastReadByteOffset = 0;
        _lastReadLogPath = null;
    }

    private void ResetLogState()
    {
        _allLogLines.Clear();
        FilteredLogLines.Clear();
        _lastReadByteOffset = 0;
        _lastReadLogPath = null;
        LogHasContent = false;
    }

    internal Task RefreshLogsAsync(bool ignoreTabCheck = false)
    {
        if (!ignoreTabCheck && SelectedTab != "Logs")
            return Task.CompletedTask;

        if (_inFlightRefreshTask is { IsCompleted: false } existing)
            return existing;

        var task = RefreshLogsCoreAsync();
        _inFlightRefreshTask = task;
        return task;
    }

    private async Task RefreshLogsCoreAsync()
    {
        var isLive = SelectedLogSource == "Live Log";
        var path = isLive
            ? LogFilePath
            : Path.Combine(Instance.Path, "logs", "latest.log");

        bool fullJava = LogsFullJava && isLive;
        bool sourceChanged = !string.Equals(_lastReadLogPath, path, StringComparison.OrdinalIgnoreCase) ||
                             _lastLogsFullJava != fullJava;
        if (sourceChanged)
        {
            _allLogLines.Clear();
            FilteredLogLines.Clear();
            _lastReadByteOffset = 0;
            _lastReadLogPath = path;
            _lastLogsFullJava = fullJava;
        }

        try
        {
            long offsetSnapshot = _lastReadByteOffset;
            string instPath = Instance.Path;

            var (readResult, javaTail) = await Task.Run(() =>
            {
                var incremental = IncrementalLogReader.ReadIncremental(path, offsetSnapshot);
                List<LogLineItem>? extraJava = null;
                if (fullJava && (incremental.WasReset || offsetSnapshot == 0 || incremental.AddedLines.Count > 0))
                {
                    extraJava = IncrementalLogReader.ReadGameJavaLogTail(instPath);
                }
                return (incremental, extraJava);
            });

            // Abort applying stale results if user switched source while reading
            if (!string.Equals(_lastReadLogPath, path, StringComparison.OrdinalIgnoreCase))
                return;

            if (!readResult.FileExists)
            {
                if (_allLogLines.Count > 0 || LogHasContent)
                    ResetLogState();
                return;
            }

            _lastReadByteOffset = readResult.NewByteOffset;

            if (readResult.WasReset)
            {
                _allLogLines.Clear();
                FilteredLogLines.Clear();
            }

            bool hasNewLines = readResult.AddedLines.Count > 0 || (javaTail != null && javaTail.Count > 0);
            if (!hasNewLines && !readResult.WasReset)
            {
                LogHasContent = _allLogLines.Count > 0;
                return;
            }

            if (fullJava && javaTail != null && javaTail.Count > 0)
            {
                // Full Java mode appends a snapshot tail; merge cleanly and enforce buffer limit
                AppendLinesToBuffer(readResult.AddedLines, rebuildFiltered: true);
                AppendLinesToBuffer(javaTail, rebuildFiltered: true);
                RebuildFilteredLogLines();
            }
            else if (readResult.AddedLines.Count > 0)
            {
                AppendLinesToBuffer(readResult.AddedLines, rebuildFiltered: false);
            }

            LogHasContent = _allLogLines.Count > 0;
            if (hasNewLines)
                LogLinesAppended?.Invoke();
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Logs] Refresh failed for '{Instance.Name}': {ex.Message}");
        }
        finally
        {
            _inFlightRefreshTask = null;
        }
    }

    private void AppendLinesToBuffer(IReadOnlyList<LogLineItem> newLines, bool rebuildFiltered)
    {
        if (newLines.Count == 0)
            return;

        int overflow = (_allLogLines.Count + newLines.Count) - MaxLogBufferLines;
        bool trimmed = false;

        if (overflow > 0)
        {
            if (overflow >= _allLogLines.Count)
            {
                _allLogLines.Clear();
                int startIdx = Math.Max(0, newLines.Count - MaxLogBufferLines);
                for (int i = startIdx; i < newLines.Count; i++)
                    _allLogLines.Add(newLines[i]);
            }
            else
            {
                _allLogLines.RemoveRange(0, overflow);
                _allLogLines.AddRange(newLines);
            }
            trimmed = true;
        }
        else
        {
            _allLogLines.AddRange(newLines);
        }

        if (rebuildFiltered)
            return;

        if (trimmed)
        {
            RebuildFilteredLogLines();
            return;
        }

        var query = LogSearchQuery?.Trim();
        var level = LogFilterLevel;
        bool showSys = LogsShowSystemMessages;

        for (int i = 0; i < newLines.Count; i++)
        {
            var item = newLines[i];
            if (item.MatchesFilter(level, query, showSys))
                FilteredLogLines.Add(item);
        }

        while (FilteredLogLines.Count > MaxLogBufferLines)
            FilteredLogLines.RemoveAt(0);
    }

    private void RebuildFilteredLogLines()
    {
        FilteredLogLines.Clear();
        if (_allLogLines.Count == 0)
            return;

        var query = LogSearchQuery?.Trim();
        var level = LogFilterLevel;
        bool showSys = LogsShowSystemMessages;

        for (int i = 0; i < _allLogLines.Count; i++)
        {
            var item = _allLogLines[i];
            if (item.MatchesFilter(level, query, showSys))
                FilteredLogLines.Add(item);
        }
    }

    public string GetFilteredLogTextSnapshot()
    {
        if (FilteredLogLines.Count == 0)
            return string.Empty;

        return string.Join(Environment.NewLine, FilteredLogLines.Select(l => l.Text));
    }

    [RelayCommand]
    public void ClearLogs()
    {
        _allLogLines.Clear();
        FilteredLogLines.Clear();
        LogHasContent = false;
    }

    [RelayCommand]
    private void OpenLogFile()
    {
        try
        {
            var latestLog = Path.Combine(Instance.Path, "logs", "latest.log");
            var liveLog = LogFilePath;
            var target = SelectedLogSource == "Live Log"
                ? (File.Exists(liveLog) ? liveLog : (File.Exists(latestLog) ? latestLog : null))
                : (File.Exists(latestLog) ? latestLog : (File.Exists(liveLog) ? liveLog : null));

            if (target != null)
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            else
            {
                var baseDir = FolderOpener.ResolveInstanceFolderPath(Instance);
                if (!string.IsNullOrWhiteSpace(baseDir))
                    FolderOpener.EnsureAndOpen(Path.Combine(baseDir, "logs"));
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Logs] Failed to open log file: {ex.Message}");
        }
    }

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

    private bool CanUploadLogsToMcloGs() => LogHasContent && !IsUploadingLog;

    [RelayCommand(CanExecute = nameof(CanUploadLogsToMcloGs))]
    private async Task UploadLogsToMcloGsAsync()
    {
        if (IsUploadingLog)
            return;

        var snapshot = GetFilteredLogTextSnapshot();
        if (string.IsNullOrWhiteSpace(snapshot))
            return;

        IsUploadingLog = true;
        try
        {
            var result = await _mcloGsUploadService.UploadAsync(snapshot);
            if (result.Success && !string.IsNullOrWhiteSpace(result.Url))
            {
                await CopyTextToClipboardAsync(result.Url);
                _host.ShowToast(L10n.T("logs_share_copied"), "success");
            }
            else
            {
                LauncherLog.Error($"[Logs] Failed to upload log to mclo.gs: {result.Error}");
                _host.ShowToast(L10n.T("logs_share_failed"), "error");
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("[Logs] Unexpected error uploading log to mclo.gs", ex);
            _host.ShowToast(L10n.T("logs_share_failed"), "error");
        }
        finally
        {
            IsUploadingLog = false;
        }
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
