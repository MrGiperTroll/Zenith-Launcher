using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Instances;

/// <summary>
/// Creates Windows desktop (.lnk) shortcuts launching a specific profile with its custom icon
/// via IShellLinkW / IPersistFile COM interop (no PowerShell script generation).
/// </summary>
internal static class InstanceShortcutService
{
    private const int MaxDescriptionLength = 260;

    internal static string BuildShortcutArguments(InstanceModel inst, string? extraLaunchArgs = null)
    {
        var cleanName = StripControlChars(inst.Name ?? string.Empty);
        var baseArgs = $"--launch {QuoteWindowsArg(cleanName)}";
        var extra = StripControlChars(extraLaunchArgs ?? string.Empty).Trim();
        return extra.Length == 0
            ? baseArgs
            : $"{baseArgs} {extra}";
    }

    public static bool CreateWindowsShortcut(
        InstanceModel inst,
        string shortcutPath,
        string exePath,
        string workDir,
        string? extraLaunchArgs = null,
        string? displayLabel = null)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var fullShortcutPath = Path.GetFullPath(StripControlChars(shortcutPath));
        var iconPath = StripControlChars(exePath);
        var customIco = ShortcutIconService.GetOrCreateInstanceIco(inst);
        if (!string.IsNullOrEmpty(customIco) && File.Exists(customIco))
            iconPath = StripControlChars(customIco);

        var arguments = BuildShortcutArguments(inst, extraLaunchArgs);
        var label = StripControlChars(string.IsNullOrWhiteSpace(displayLabel) ? inst.Name : displayLabel);
        var version = StripControlChars(inst.Version ?? string.Empty);
        var description = $"Launch {label} (Minecraft {version}) - Zenith Launcher";
        if (description.Length > MaxDescriptionLength)
            description = description[..MaxDescriptionLength];

        var parentDir = Path.GetDirectoryName(fullShortcutPath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        object? shellLinkObj = null;
        try
        {
            shellLinkObj = new ShellLink();
            var link = (IShellLinkW)shellLinkObj;
            link.SetPath(StripControlChars(exePath));
            link.SetArguments(arguments);
            link.SetWorkingDirectory(StripControlChars(workDir));
            link.SetIconLocation(iconPath, 0);
            link.SetDescription(description);

            var persistFile = (IPersistFile)shellLinkObj;
            persistFile.Save(fullShortcutPath, fRemember: true);
            return File.Exists(fullShortcutPath);
        }
        finally
        {
            if (shellLinkObj != null && Marshal.IsComObject(shellLinkObj))
                Marshal.FinalReleaseComObject(shellLinkObj);
        }
    }

    private static string QuoteWindowsArg(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        int slashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                slashes++;
            }
            else if (ch == '"')
            {
                sb.Append('\\', slashes * 2 + 1).Append('"');
                slashes = 0;
            }
            else
            {
                if (slashes > 0) sb.Append('\\', slashes);
                slashes = 0;
                sb.Append(ch);
            }
        }
        if (slashes > 0) sb.Append('\\', slashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    private static string StripControlChars(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch >= 0x20 && ch != 0x7F)
                sb.Append(ch);
        }
        return sb.ToString();
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class ShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
