using System;
using System.Diagnostics;
using System.IO;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Instances;

/// <summary>
/// Creates Windows desktop (.lnk) shortcuts launching a specific profile with its custom icon.
/// </summary>
internal static class InstanceShortcutService
{
    internal static string BuildShortcutArguments(InstanceModel inst, string? extraLaunchArgs = null)
    {
        var baseArgs = $"--launch \"{inst.Name}\"";
        return string.IsNullOrWhiteSpace(extraLaunchArgs)
            ? baseArgs
            : $"{baseArgs} {extraLaunchArgs.Trim()}";
    }

    public static bool CreateWindowsShortcut(
        InstanceModel inst,
        string shortcutPath,
        string exePath,
        string workDir,
        string? extraLaunchArgs = null,
        string? displayLabel = null)
    {
        var iconLocation = $"{EscapePs(exePath)},0";
        var customIco = ShortcutIconService.GetOrCreateInstanceIco(inst);
        if (!string.IsNullOrEmpty(customIco))
            iconLocation = $"{EscapePs(customIco)},0";

        var arguments = BuildShortcutArguments(inst, extraLaunchArgs);
        var label = string.IsNullOrWhiteSpace(displayLabel) ? inst.Name : displayLabel;

        var script =
            "$ws = New-Object -ComObject WScript.Shell\n" +
            $"$sc = $ws.CreateShortcut('{EscapePs(shortcutPath)}')\n" +
            $"$sc.TargetPath = '{EscapePs(exePath)}'\n" +
            $"$sc.Arguments = '{EscapePs(arguments)}'\n" +
            $"$sc.WorkingDirectory = '{EscapePs(workDir)}'\n" +
            $"$sc.IconLocation = '{iconLocation}'\n" +
            $"$sc.Description = 'Launch {EscapePs(label)} (Minecraft {inst.Version}) - Zenith Launcher'\n" +
            "$sc.Save()\n";

        var scriptPath = Path.Combine(Path.GetTempPath(), $"zenith_shortcut_{Guid.NewGuid():N}.ps1");
        File.WriteAllText(scriptPath, script);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -NoLogo -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p != null && !p.WaitForExit(15000))
                p.Kill(true);

            return File.Exists(shortcutPath);
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { }
        }
    }

    private static string EscapePs(string s) => s.Replace("'", "''");
}
