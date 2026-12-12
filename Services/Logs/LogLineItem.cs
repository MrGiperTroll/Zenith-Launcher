using System;

namespace ZenithLauncher.Services.Logs;

public enum LogLineLevel
{
    Other = 0,
    Info = 1,
    Warn = 2,
    Error = 3
}

/// <summary>
/// Immutable pre-parsed log line for virtualized log viewers (zero per-render level parsing).
/// </summary>
public sealed class LogLineItem
{
    public string Text { get; }
    public LogLineLevel Level { get; }
    public bool IsSystem { get; }

    public bool IsError => Level == LogLineLevel.Error;
    public bool IsWarn => Level == LogLineLevel.Warn;
    public bool IsInfo => Level == LogLineLevel.Info;

    public LogLineItem(string text, LogLineLevel level, bool isSystem)
    {
        Text = text;
        Level = level;
        IsSystem = isSystem;
    }

    public static LogLineItem Parse(string line)
    {
        var safeText = line ?? string.Empty;
        return new LogLineItem(safeText, ClassifyLevel(safeText), ClassifySystemMessage(safeText));
    }

    public bool MatchesFilter(string filterLevel, string? searchQuery, bool showSystemMessages)
    {
        if (!showSystemMessages && IsSystem)
            return false;

        if (!string.IsNullOrEmpty(searchQuery) &&
            !Text.Contains(searchQuery, StringComparison.OrdinalIgnoreCase))
            return false;

        return filterLevel switch
        {
            "Error" => IsError,
            "Warn" => IsWarn,
            "Info" => IsInfo,
            _ => true
        };
    }

    public static LogLineLevel ClassifyLevel(string line)
    {
        if (string.IsNullOrEmpty(line))
            return LogLineLevel.Other;

        if (line.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("/ERROR]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Exception", StringComparison.OrdinalIgnoreCase))
            return LogLineLevel.Error;

        if (line.Contains("[WARN", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("/WARN]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Warning", StringComparison.OrdinalIgnoreCase))
            return LogLineLevel.Warn;

        if (line.Contains("[INFO", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("/INFO]", StringComparison.OrdinalIgnoreCase))
            return LogLineLevel.Info;

        return LogLineLevel.Other;
    }

    public static bool ClassifySystemMessage(string line)
    {
        if (string.IsNullOrEmpty(line))
            return false;

        return line.StartsWith("--- ", StringComparison.Ordinal) ||
               line.StartsWith("[DEBUG]", StringComparison.Ordinal) ||
               line.StartsWith("[ERROR]", StringComparison.Ordinal) ||
               line.StartsWith("[FATAL]", StringComparison.Ordinal) ||
               line.StartsWith("[CRITICAL", StringComparison.Ordinal);
    }
}
