using System;
using System.Diagnostics;
using System.IO;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

/// <summary>
/// Shared helper for safely ensuring target directories exist before opening them in the system file explorer.
/// </summary>
internal static class FolderOpener
{
    public static string? ResolveInstanceFolderPath(InstanceModel? instance)
    {
        if (instance == null)
            return null;

        if (!string.IsNullOrWhiteSpace(instance.Path) && !WindowsPathSafety.HasAlternateDataStream(instance.Path))
            return instance.Path;

        if (WindowsPathSafety.IsValidInstanceId(instance.Id))
            return Path.Combine(ZenithPaths.AppDataDir, "instances", instance.Id);

        return null;
    }

    public static bool EnsureAndOpen(string? path, Action<string>? openAction = null)
    {
        if (string.IsNullOrWhiteSpace(path) || WindowsPathSafety.HasAlternateDataStream(path))
            return false;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            LauncherLog.Warn($"Ignoring invalid folder path '{path}': {ex.Message}");
            return false;
        }

        if (File.Exists(fullPath))
            return false;

        Directory.CreateDirectory(fullPath);

        if (openAction != null)
        {
            openAction(fullPath);
        }
        else
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fullPath,
                UseShellExecute = true,
                Verb = "open"
            });
        }

        return true;
    }
}
