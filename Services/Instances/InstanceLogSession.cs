using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Logs;

namespace ZenithLauncher.Services.Instances;

internal sealed class InstanceLogSession(InstanceModel instance, IList<LogLineItem> visible, Action<bool> setContent)
{
    public const int MaxLogBufferLines = IncrementalLogReader.DefaultMaxBufferLines;

    private readonly List<LogLineItem> _allLogLines = new();
    private List<LogLineItem> _javaTailLines = new();
    private long _lastReadByteOffset;
    private string? _lastReadLogPath;
    private bool _lastLogsFullJava;
    private Task? _inFlightRefreshTask;
    private bool _activeLive;
    private bool _activeFullJava;
    private bool _hasPendingRefresh;
    private bool _pendingLive;
    private bool _pendingFullJava;
    private volatile bool _stopped;

    private bool _hasContent;
    private string? _query;
    private string _level = "All";
    private bool _showSystem = true;
    public event Action? LinesAppended;

    private void SetContent(bool value)
    {
        _hasContent = value;
        setContent(value);
    }

    public void Filter(string? query, string level, bool showSystem)
    {
        _query = query?.Trim();
        _level = level;
        _showSystem = showSystem;
        RebuildFilteredLogLines();
    }

    internal string LogFilePath
    {
        get
        {
            var logsDir = Path.Combine(ZenithPaths.AppDataDir, "logs");
            var safeId = WindowsPathSafety.IsValidInstanceId(instance.Id)
                ? instance.Id
                : "invalid_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(instance.Id ?? string.Empty)))[..16];
            var candidate = Path.Combine(logsDir, $"instance_{safeId}.log");
            if (!WindowsPathSafety.IsDirectChildOf(candidate, logsDir))
                throw new InvalidDataException($"Instance log path escapes logs directory for ID '{instance.Id}'.");
            return candidate;
        }
    }

    public void Stop()
    {
        _stopped = true;
        _hasPendingRefresh = false;
    }

    public void Resume() => _stopped = false;

    public void ResetLogReadOffset()
    {
        _lastReadByteOffset = 0;
        _lastReadLogPath = null;
    }

    public void ResetLogState()
    {
        _allLogLines.Clear();
        _javaTailLines.Clear();
        visible.Clear();
        _lastReadByteOffset = 0;
        _lastReadLogPath = null;
        _hasPendingRefresh = false;
        SetContent(false);
    }

    public Task RefreshAsync(bool live, bool fullJava)
    {
        if (_stopped)
            return Task.CompletedTask;
        if (_inFlightRefreshTask is { IsCompleted: false } existing)
        {
            if (live != _activeLive || fullJava != _activeFullJava || _hasPendingRefresh)
            {
                _hasPendingRefresh = true;
                _pendingLive = live;
                _pendingFullJava = fullJava;
            }
            return existing;
        }

        _activeLive = live;
        _activeFullJava = fullJava;
        var task = RefreshLogsCoreAsync(live, fullJava);
        _inFlightRefreshTask = task;
        return task;
    }

    private async Task RefreshLogsCoreAsync(bool isLive, bool includeJava)
    {
        try
        {
            while (!_stopped)
            {
                _activeLive = isLive;
                _activeFullJava = includeJava;

                var path = isLive
                    ? LogFilePath
                    : Path.Combine(instance.Path, "logs", "latest.log");

                bool fullJava = includeJava && isLive;
                bool sourceChanged = !string.Equals(_lastReadLogPath, path, StringComparison.OrdinalIgnoreCase) ||
                                     _lastLogsFullJava != fullJava;
                if (sourceChanged)
                {
                    _allLogLines.Clear();
                    _javaTailLines.Clear();
                    visible.Clear();
                    _lastReadByteOffset = 0;
                    _lastReadLogPath = path;
                    _lastLogsFullJava = fullJava;
                }

                long offsetSnapshot = _lastReadByteOffset;
                string instPath = instance.Path;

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

                if (_stopped)
                    return;

                if (_hasPendingRefresh && (_pendingLive != isLive || _pendingFullJava != includeJava))
                {
                    isLive = _pendingLive;
                    includeJava = _pendingFullJava;
                    _hasPendingRefresh = false;
                    continue;
                }

                // Abort applying stale results if user switched source while reading
                if (!string.Equals(_lastReadLogPath, path, StringComparison.OrdinalIgnoreCase) ||
                    _lastLogsFullJava != fullJava)
                {
                    if (!_hasPendingRefresh)
                        return;
                    isLive = _pendingLive;
                    includeJava = _pendingFullJava;
                    _hasPendingRefresh = false;
                    continue;
                }

                if (!readResult.FileExists)
                {
                    if (_allLogLines.Count > 0 || _javaTailLines.Count > 0 || _hasContent)
                        ResetLogState();
                }
                else
                {
                    _lastReadByteOffset = readResult.NewByteOffset;

                    if (readResult.WasReset)
                    {
                        _allLogLines.Clear();
                        _javaTailLines.Clear();
                        visible.Clear();
                    }

                    bool hasNewLines = readResult.AddedLines.Count > 0 || (fullJava && javaTail != null && javaTail.Count > 0);
                    if (!hasNewLines && !readResult.WasReset)
                    {
                        SetContent(_allLogLines.Count > 0 || _javaTailLines.Count > 0);
                    }
                    else
                    {
                        if (fullJava && javaTail != null)
                        {
                            // Keep latest.log tail in a separate replaceable slice so it never duplicates inside _allLogLines.
                            AppendLinesToBuffer(readResult.AddedLines, rebuildFiltered: true);
                            _javaTailLines = javaTail;
                            RebuildFilteredLogLines();
                        }
                        else if (readResult.AddedLines.Count > 0)
                        {
                            AppendLinesToBuffer(readResult.AddedLines, rebuildFiltered: false);
                        }

                        SetContent(_allLogLines.Count > 0 || _javaTailLines.Count > 0);
                        if (hasNewLines)
                            LinesAppended?.Invoke();
                    }
                }

                if (!_hasPendingRefresh)
                    break;

                isLive = _pendingLive;
                includeJava = _pendingFullJava;
                _hasPendingRefresh = false;
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Logs] Refresh failed for '{instance.Name}': {ex.Message}");
        }
        finally
        {
            _inFlightRefreshTask = null;
            _hasPendingRefresh = false;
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

        AppendMatches(newLines);

        while (visible.Count > MaxLogBufferLines)
            visible.RemoveAt(0);
    }

    private void RebuildFilteredLogLines()
    {
        visible.Clear();
        if (_allLogLines.Count == 0 && _javaTailLines.Count == 0)
            return;

        AppendMatches(_allLogLines);
        if (_javaTailLines.Count > 0)
            AppendMatches(_javaTailLines);
    }

    private void AppendMatches(IReadOnlyList<LogLineItem> lines)
    {
        var (level, query, showSys) = (_level, _query, _showSystem);
        for (int i = 0; i < lines.Count; i++)
        {
            var item = lines[i];
            if (item.MatchesFilter(level, query, showSys))
                visible.Add(item);
        }
    }

    public void ClearLogs()
    {
        _allLogLines.Clear();
        _javaTailLines.Clear();
        visible.Clear();
        SetContent(false);
    }

    public void OpenLogFile(bool live)
    {
        try
        {
            var latestLog = Path.Combine(instance.Path, "logs", "latest.log");
            var liveLog = LogFilePath;
            var target = live
                ? (File.Exists(liveLog) ? liveLog : (File.Exists(latestLog) ? latestLog : null))
                : (File.Exists(latestLog) ? latestLog : (File.Exists(liveLog) ? liveLog : null));

            if (target != null)
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            else
            {
                var baseDir = FolderOpener.ResolveInstanceFolderPath(instance);
                if (!string.IsNullOrWhiteSpace(baseDir))
                    FolderOpener.EnsureAndOpen(Path.Combine(baseDir, "logs"));
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Logs] Failed to open log file: {ex.Message}");
        }
    }

}
