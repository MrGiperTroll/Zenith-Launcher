using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Live and file-based log tailing, filtering, line wrapping, and clipboard export
/// for the Edit Instance Logs tab.
/// </summary>
public partial class EditInstanceViewModel
{
    // ----- Logs -----
    [ObservableProperty]
    private string _logText = L10n.T("logs_empty_hint");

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

    partial void OnLogsFollowOutputChanged(bool value) { RefreshLogs(); ScheduleSettingsSave(); }
    partial void OnLogsWrapLinesChanged(bool value) { OnPropertyChanged(nameof(LogTextWrapping)); ScheduleSettingsSave(); }
    partial void OnLogsShowSystemMessagesChanged(bool value) { RefreshLogs(); ScheduleSettingsSave(); }
    partial void OnLogsFullJavaChanged(bool value) { RefreshLogs(); ScheduleSettingsSave(); }

    [ObservableProperty]
    private string _logSearchQuery = "";

    partial void OnLogSearchQueryChanged(string value) => UpdateFilteredLogText();

    [ObservableProperty]
    private string _logFilterLevel = "All";

    partial void OnLogFilterLevelChanged(string value)
    {
        UpdateFilteredLogText();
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

    partial void OnSelectedLogSourceChanged(string value) => RefreshLogs();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogExpandText))]
    private bool _isLogExpanded;

    public string LogExpandText => IsLogExpanded ? L10n.T("logs_collapse") : L10n.T("logs_expand");

    [RelayCommand]
    public void ToggleLogExpand()
    {
        IsLogExpanded = !IsLogExpanded;
    }

    private string _cachedFilteredLogText = "";
    public string FilteredLogText => _cachedFilteredLogText;

    private void OnLogTimerTick(object? sender, EventArgs e) => RefreshLogs();

    private void UpdateFilteredLogText()
    {
        if (string.IsNullOrEmpty(LogText))
        {
            _cachedFilteredLogText = "";
        }
        else if (LogFilterLevel == "All" && string.IsNullOrWhiteSpace(LogSearchQuery))
        {
            _cachedFilteredLogText = LogText;
        }
        else
        {
            var lines = LogText.Split('\n');
            var query = LogSearchQuery?.Trim();
            var filtered = lines.Where(line =>
            {
                if (!string.IsNullOrEmpty(query) && !line.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return false;

                if (LogFilterLevel == "Error")
                    return line.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase) ||
                           line.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
                           line.Contains("Exception", StringComparison.OrdinalIgnoreCase);

                if (LogFilterLevel == "Warn")
                    return line.Contains("[WARN", StringComparison.OrdinalIgnoreCase) ||
                           line.Contains("Warning", StringComparison.OrdinalIgnoreCase);

                if (LogFilterLevel == "Info")
                    return line.Contains("[INFO", StringComparison.OrdinalIgnoreCase);

                return true;
            });

            _cachedFilteredLogText = string.Join('\n', filtered);
        }
        OnPropertyChanged(nameof(FilteredLogText));
    }

    public Avalonia.Media.TextWrapping LogTextWrapping =>
        LogsWrapLines ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap;

    private string LogFilePath =>
        Path.Combine(ZenithPaths.AppDataDir, "logs", $"instance_{Instance.Id}.log");

    private DateTime _lastLogModifiedUtc;
    private long _lastLogLength;
    private bool _isRefreshingLogs;

    private async void RefreshLogs()
    {
        if (SelectedTab != "Logs" || _isRefreshingLogs) return;

        var isLive = SelectedLogSource == "Live Log";
        if (isLive && !Instance.HasLaunchedInCurrentSession && !Instance.IsRunning)
        {
            LogText = string.Empty;
            LogHasContent = false;
            _lastLogLength = 0;
            _lastLogModifiedUtc = default;
            UpdateFilteredLogText();
            return;
        }

        var path = isLive
            ? LogFilePath
            : Path.Combine(Instance.Path, "logs", "latest.log");

        if (!File.Exists(path))
        {
            LogText = string.Empty;
            LogHasContent = false;
            _lastLogLength = 0;
            _lastLogModifiedUtc = default;
            UpdateFilteredLogText();
            return;
        }

        try
        {
            var info = new FileInfo(path);
            var modUtc = info.LastWriteTimeUtc;
            var len = info.Length;
            if (modUtc == _lastLogModifiedUtc && len == _lastLogLength && LogHasContent)
            {
                return;
            }

            _isRefreshingLogs = true;
            _lastLogModifiedUtc = modUtc;
            _lastLogLength = len;

            bool showSys = LogsShowSystemMessages;
            bool fullJava = LogsFullJava && isLive;
            string instPath = Instance.Path;

            var (text, hasContent) = await Task.Run(() =>
            {
                var sb = new StringBuilder();
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length > 96 * 1024)
                    {
                        fs.Seek(fs.Length - 96 * 1024, SeekOrigin.Begin);
                    }
                    using var reader = new StreamReader(fs, Encoding.UTF8);
                    if (fs.Position > 0)
                    {
                        reader.ReadLine(); // discard partial line
                    }
                    var lines = new List<string>();
                    string? l;
                    while ((l = reader.ReadLine()) != null)
                    {
                        if (!showSys && IsSystemMessage(l)) continue;
                        lines.Add(l);
                    }

                    if (lines.Count > 0)
                    {
                        const int maxDisplayLines = 300;
                        var tail = lines.Skip(Math.Max(0, lines.Count - maxDisplayLines));
                        foreach (var line in tail) sb.AppendLine(line);
                    }
                }
                catch { }

                if (fullJava)
                {
                    AppendGameJavaLogs(sb, instPath);
                }

                var res = sb.ToString().TrimEnd('\r', '\n');
                return (res, res.Length > 0);
            });

            LogText = text;
            LogHasContent = hasContent;
            UpdateFilteredLogText();
        }
        catch { }
        finally
        {
            _isRefreshingLogs = false;
        }
    }

    [RelayCommand]
    private void OpenLogFile()
    {
        try
        {
            var latestLog = Path.Combine(Instance.Path, "logs", "latest.log");
            var liveLog = LogFilePath;
            var target = File.Exists(latestLog) ? latestLog : (File.Exists(liveLog) ? liveLog : null);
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
        catch { }
    }

    private static bool IsSystemMessage(string line)
    {
        if (string.IsNullOrEmpty(line)) return false;
        return line.StartsWith("--- ", StringComparison.Ordinal) ||
               line.StartsWith("[DEBUG]", StringComparison.Ordinal) ||
               line.StartsWith("[ERROR]", StringComparison.Ordinal) ||
               line.StartsWith("[FATAL]", StringComparison.Ordinal) ||
               line.StartsWith("[CRITICAL", StringComparison.Ordinal);
    }

    private static void AppendGameJavaLogs(StringBuilder sb, string instancePath)
    {
        var logFiles = new[] { Path.Combine(instancePath, "logs", "latest.log"), Path.Combine(instancePath, "logs", "debug.log") };
        foreach (var path in logFiles)
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > 64 * 1024)
                {
                    fs.Seek(fs.Length - 64 * 1024, SeekOrigin.Begin);
                }
                using var reader = new StreamReader(fs, Encoding.UTF8);
                if (fs.Position > 0)
                {
                    reader.ReadLine(); // discard partial line
                }
                var allLines = new List<string>();
                string? line;
                while ((line = reader.ReadLine()) != null)
                    allLines.Add(line);

                if (allLines.Count == 0) continue;

                var fileName = Path.GetFileName(path);
                sb.AppendLine();
                sb.AppendLine($"----- {fileName} (latest {Math.Min(150, allLines.Count)} lines) -----");
                var tail = allLines.Skip(Math.Max(0, allLines.Count - 150));
                foreach (var l in tail)
                    sb.AppendLine(l);
                break;
            }
            catch { }
        }
    }

    [RelayCommand]
    private async Task CopyLogsAsync()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
        {
            var clipboard = Avalonia.Controls.TopLevel.GetTopLevel(window)?.Clipboard;
            if (clipboard != null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(LogText));
                await clipboard.SetDataAsync(transfer);
            }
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
