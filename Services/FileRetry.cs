using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// Windows file-operation helpers. Files under a running server or a busy
/// indexer are transiently locked — a blind single attempt turns that into a
/// user-facing error, so mutating ops retry a few times before giving up.
/// </summary>
public static class FileRetry
{
    private const int Attempts = 5;
    private const int DelayMs = 150;

    public static void DeleteFile(string path)
    {
        Run(() => File.Delete(path));
    }

    public static void DeleteDirectory(string path, bool recursive)
    {
        Run(() =>
        {
            if (!Directory.Exists(path))
                return;

            if (recursive)
                ClearReadOnlyAttributes(path);

            Directory.Delete(path, recursive);
        });
    }

    private static void ClearReadOnlyAttributes(string rootPath)
    {
        var rootAttrs = File.GetAttributes(rootPath);
        if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
            return;

        if ((rootAttrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(rootPath, rootAttrs & ~FileAttributes.ReadOnly);

        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var file in Directory.EnumerateFiles(current))
            {
                try
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReparsePoint) == 0 && (attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                }
                catch (FileNotFoundException)
                {
                    // File vanished concurrently before deletion.
                }
            }

            foreach (var subDir in Directory.EnumerateDirectories(current))
            {
                try
                {
                    var attrs = File.GetAttributes(subDir);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        continue;

                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(subDir, attrs & ~FileAttributes.ReadOnly);

                    stack.Push(subDir);
                }
                catch (DirectoryNotFoundException)
                {
                    // Subdirectory vanished concurrently before deletion.
                }
            }
        }
    }

    public static void MoveFile(string source, string dest, bool overwrite = true)
    {
        Run(() => File.Move(source, dest, overwrite));
    }

    public static void MoveDirectory(string source, string dest)
    {
        Run(() => Directory.Move(source, dest));
    }

    public static async Task RunAsync(Func<Task> action, CancellationToken ct = default)
    {
        Exception? last = null;
        for (var i = 0; i < Attempts; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await action().ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (IsLocked(ex))
            {
                last = ex;
                await Task.Delay(DelayMs, ct).ConfigureAwait(false);
            }
        }
        if (last != null) throw last;
    }

    private static void Run(Action action)
    {
        Exception? last = null;
        for (var i = 0; i < Attempts; i++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (IsLocked(ex))
            {
                last = ex;
                Thread.Sleep(DelayMs);
            }
        }
        if (last != null) throw last;
    }

    private static bool IsLocked(Exception ex) =>
        ex is IOException || ex is UnauthorizedAccessException;
}
