using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ZenithLauncher.Services.Logs;

public readonly record struct IncrementalLogReadResult(
    IReadOnlyList<LogLineItem> AddedLines,
    long NewByteOffset,
    bool WasReset,
    bool FileExists);

/// <summary>
/// Incremental byte-offset log file reader with safe tail seeking on large files
/// and automatic truncation/overwrite detection.
/// </summary>
public static class IncrementalLogReader
{
    public const int DefaultInitialTailBytes = 256 * 1024;
    public const int DefaultMaxBufferLines = 4000;
    private const int JavaLogTailBytes = 64 * 1024;

    public static IncrementalLogReadResult ReadIncremental(
        string path,
        long lastByteOffset,
        int initialTailBytes = DefaultInitialTailBytes)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new IncrementalLogReadResult(
                Array.Empty<LogLineItem>(),
                0,
                WasReset: lastByteOffset > 0,
                FileExists: false);
        }

        try
        {
            using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            long fileLength = fs.Length;
            bool wasReset = false;
            long startOffset = Math.Max(0, lastByteOffset);

            if (fileLength < startOffset)
            {
                wasReset = true;
                startOffset = 0;
            }

            if (startOffset > 0 && fileLength == startOffset)
            {
                return new IncrementalLogReadResult(
                    Array.Empty<LogLineItem>(),
                    startOffset,
                    WasReset: false,
                    FileExists: true);
            }

            bool seekedMidFile = false;
            if (startOffset == 0 && initialTailBytes > 0 && fileLength > initialTailBytes)
            {
                startOffset = fileLength - initialTailBytes;
                seekedMidFile = true;
            }

            if (startOffset > 0)
            {
                fs.Seek(startOffset, SeekOrigin.Begin);
            }

            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: startOffset == 0);
            if (seekedMidFile)
            {
                _ = reader.ReadLine(); // discard partial leading line
            }

            var added = new List<LogLineItem>();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                added.Add(LogLineItem.Parse(line));
            }

            long newOffset = fs.Position;
            return new IncrementalLogReadResult(added, newOffset, wasReset, FileExists: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"[Logs] Incremental read skipped for '{path}': {ex.Message}");
            return new IncrementalLogReadResult(
                Array.Empty<LogLineItem>(),
                lastByteOffset,
                WasReset: false,
                FileExists: File.Exists(path));
        }
    }

    public static List<LogLineItem> ReadGameJavaLogTail(string instancePath, int maxLines = 150)
    {
        var result = new List<LogLineItem>();
        if (string.IsNullOrWhiteSpace(instancePath))
            return result;

        var logFiles = new[]
        {
            Path.Combine(instancePath, "logs", "latest.log"),
            Path.Combine(instancePath, "logs", "debug.log")
        };

        foreach (var path in logFiles)
        {
            if (!File.Exists(path))
                continue;

            try
            {
                using var fs = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                bool seekedMidFile = false;
                if (fs.Length > JavaLogTailBytes)
                {
                    fs.Seek(fs.Length - JavaLogTailBytes, SeekOrigin.Begin);
                    seekedMidFile = true;
                }

                using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: !seekedMidFile);
                if (seekedMidFile)
                {
                    _ = reader.ReadLine();
                }

                var rawLines = new List<string>();
                string? line;
                while ((line = reader.ReadLine()) != null)
                    rawLines.Add(line);

                if (rawLines.Count == 0)
                    continue;

                var fileName = Path.GetFileName(path);
                int count = Math.Min(maxLines, rawLines.Count);
                result.Add(LogLineItem.Parse(string.Empty));
                result.Add(LogLineItem.Parse($"----- {fileName} (latest {count} lines) -----"));

                int startIdx = Math.Max(0, rawLines.Count - maxLines);
                for (int i = startIdx; i < rawLines.Count; i++)
                    result.Add(LogLineItem.Parse(rawLines[i]));

                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LauncherLog.Warn($"[Logs] Java log tail read skipped for '{path}': {ex.Message}");
            }
        }

        return result;
    }
}
