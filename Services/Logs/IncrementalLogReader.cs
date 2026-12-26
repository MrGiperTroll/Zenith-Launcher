using System;
using System.Collections.Concurrent;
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
/// Incremental byte-offset log file reader with safe tail seeking on large files,
/// newline-aligned offset tracking, and rotation/truncation detection.
/// </summary>
public static class IncrementalLogReader
{
    public const int DefaultInitialTailBytes = 256 * 1024;
    public const int DefaultMaxBufferLines = 4000;
    private const int JavaLogTailBytes = 64 * 1024;
    private const int HeaderFingerprintBytes = 128;
    private const int MaxReadChunkBytes = 16 * 1024 * 1024;

    private sealed record LogFileFingerprint(DateTime CreationTimeUtc, byte[] HeaderBytes);

    private static readonly ConcurrentDictionary<string, LogFileFingerprint> Fingerprints =
        new(StringComparer.OrdinalIgnoreCase);

    public static IncrementalLogReadResult ReadIncremental(
        string path,
        long lastByteOffset,
        int initialTailBytes = DefaultInitialTailBytes,
        bool flushTrailingLine = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new IncrementalLogReadResult(
                Array.Empty<LogLineItem>(),
                0,
                WasReset: lastByteOffset > 0,
                FileExists: false);
        }

        string cacheKey = NormalizeCacheKey(path);
        if (!File.Exists(path))
        {
            Fingerprints.TryRemove(cacheKey, out _);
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
            DateTime creationUtc = File.GetCreationTimeUtc(path);
            int headerLen = (int)Math.Min(HeaderFingerprintBytes, fileLength);
            var curHeader = headerLen > 0 ? new byte[headerLen] : Array.Empty<byte>();
            if (headerLen > 0)
                fs.ReadExactly(curHeader);

            bool wasReset = false;
            long startOffset = Math.Max(0, lastByteOffset);

            if (fileLength < startOffset)
            {
                wasReset = true;
                startOffset = 0;
            }
            else if (startOffset > 0 && Fingerprints.TryGetValue(cacheKey, out var prev))
            {
                bool creationChanged = prev.CreationTimeUtc != creationUtc;
                int compareLen = Math.Min(prev.HeaderBytes.Length, curHeader.Length);
                bool headerChanged = compareLen < prev.HeaderBytes.Length ||
                                     !curHeader.AsSpan(0, compareLen).SequenceEqual(prev.HeaderBytes.AsSpan(0, compareLen));
                if (creationChanged || headerChanged)
                {
                    wasReset = true;
                    startOffset = 0;
                }
            }

            if (startOffset > 0 && fileLength == startOffset && !wasReset)
            {
                UpdateFingerprint(cacheKey, creationUtc, curHeader);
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

            fs.Seek(startOffset, SeekOrigin.Begin);
            int bytesToRead = (int)Math.Min(fileLength - startOffset, MaxReadChunkBytes);
            var buffer = bytesToRead > 0 ? new byte[bytesToRead] : Array.Empty<byte>();
            int totalRead = 0;
            while (totalRead < bytesToRead)
            {
                int n = fs.Read(buffer, totalRead, bytesToRead - totalRead);
                if (n <= 0) break;
                totalRead += n;
            }

            var span = buffer.AsSpan(0, totalRead);
            int parseStart = 0;
            if (seekedMidFile)
            {
                int firstNl = span.IndexOf((byte)'\n');
                if (firstNl < 0)
                {
                    UpdateFingerprint(cacheKey, creationUtc, curHeader);
                    return new IncrementalLogReadResult(
                        Array.Empty<LogLineItem>(),
                        startOffset,
                        wasReset,
                        FileExists: true);
                }
                parseStart = firstNl + 1;
            }
            else if (startOffset == 0 && span.Length >= 3 &&
                     span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
            {
                parseStart = 3;
            }

            var added = new List<LogLineItem>();
            long newOffset = startOffset + (seekedMidFile ? parseStart : 0);
            var readable = span[parseStart..];
            int lastNl = readable.LastIndexOf((byte)'\n');
            if (lastNl >= 0)
            {
                int completeEnd = lastNl + 1;
                int cursor = 0;
                while (cursor < completeEnd)
                {
                    int relNl = readable.Slice(cursor, completeEnd - cursor).IndexOf((byte)'\n');
                    if (relNl < 0) break;
                    var lineSpan = readable.Slice(cursor, relNl);
                    if (!lineSpan.IsEmpty && lineSpan[^1] == (byte)'\r')
                        lineSpan = lineSpan[..^1];
                    added.Add(LogLineItem.Parse(Encoding.UTF8.GetString(lineSpan)));
                    cursor += relNl + 1;
                }
                newOffset = startOffset + parseStart + completeEnd;

                if (flushTrailingLine && completeEnd < readable.Length)
                {
                    var tailSpan = readable[completeEnd..];
                    if (!tailSpan.IsEmpty && tailSpan[^1] == (byte)'\r')
                        tailSpan = tailSpan[..^1];
                    added.Add(LogLineItem.Parse(Encoding.UTF8.GetString(tailSpan)));
                    newOffset = startOffset + span.Length;
                }
            }
            else if (flushTrailingLine && !readable.IsEmpty)
            {
                var tailSpan = readable;
                if (tailSpan[^1] == (byte)'\r')
                    tailSpan = tailSpan[..^1];
                added.Add(LogLineItem.Parse(Encoding.UTF8.GetString(tailSpan)));
                newOffset = startOffset + span.Length;
            }

            UpdateFingerprint(cacheKey, creationUtc, curHeader);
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

    private static string NormalizeCacheKey(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static void UpdateFingerprint(string cacheKey, DateTime creationUtc, byte[] headerBytes)
    {
        if (Fingerprints.Count > 256 && !Fingerprints.ContainsKey(cacheKey))
            Fingerprints.Clear();
        Fingerprints[cacheKey] = new LogFileFingerprint(creationUtc, headerBytes);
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
