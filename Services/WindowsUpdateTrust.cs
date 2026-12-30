using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZenithLauncher.Services;

internal static class WindowsUpdateTrust
{
    private const string UninstallKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{B4E7A3F1-7D2C-4A8E-9F0B-3C6D5E8A1F2B}_is1";

    internal static bool IsInstalledDistribution()
    {
        if (!OperatingSystem.IsWindows() || !string.Equals(Path.GetFileName(Environment.ProcessPath),
                "Zenith Launcher.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var app = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(UninstallKey, writable: false);
                if (key?.GetValue("InstallLocation") is string dir && Path.IsPathFullyQualified(dir)
                    && string.Equals(app, Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)),
                        StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException or ArgumentException)
            {
                LauncherLog.Warn($"Could not verify installer registration: {ex.GetType().Name}");
            }
        }
        return false;
    }

    // Trust comes from the already installed, signed launcher, never from a digest or a name in the downloaded release.
    // Unsigned bootstrap builds and certificate rotations require a manual, independently verified installation.
    internal static async Task<bool> HasTrustedPublisherAsync(string installerPath, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not string launcherPath) return false;
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("""
            $ErrorActionPreference = 'Stop'
            $trustedModule = [IO.Path]::Combine($PSHOME, 'Modules', 'Microsoft.PowerShell.Security', 'Microsoft.PowerShell.Security.psd1')
            Import-Module -Name $trustedModule -ErrorAction Stop
            $a = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:ZENITH_VERIFY_LAUNCHER
            $b = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:ZENITH_VERIFY_INSTALLER
            if ($a.Status -ne 'Valid' -or $b.Status -ne 'Valid' -or !$a.TimeStamperCertificate -or !$b.TimeStamperCertificate -or !$a.SignerCertificate -or !$b.SignerCertificate) { exit 1 }
            if ([Convert]::ToBase64String($a.SignerCertificate.RawData) -cne [Convert]::ToBase64String($b.SignerCertificate.RawData)) { exit 1 }
            exit 0
            """);
        psi.Environment["ZENITH_VERIFY_LAUNCHER"] = launcherPath;
        psi.Environment["ZENITH_VERIFY_INSTALLER"] = installerPath;
        using var process = Process.Start(psi);
        if (process == null) return false;
        try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { /* Exited between the check and cancellation. */ }
            throw;
        }
        return process.ExitCode == 0;
    }

    // This is a separate classification, never a substitute for a valid but mismatched signature.
    internal static async Task<bool> AreBothGenuinelyUnsignedAsync(string installerPath, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not string launcherPath) return false;
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("""
            $ErrorActionPreference = 'Stop'
            $trustedModule = [IO.Path]::Combine($PSHOME, 'Modules', 'Microsoft.PowerShell.Security', 'Microsoft.PowerShell.Security.psd1')
            Import-Module -Name $trustedModule -ErrorAction Stop
            $a = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:ZENITH_VERIFY_LAUNCHER
            $b = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:ZENITH_VERIFY_INSTALLER
            if ($a.Status -ne 'NotSigned' -or $b.Status -ne 'NotSigned' -or $a.SignatureType -ne 'None' -or $b.SignatureType -ne 'None' -or $a.SignerCertificate -or $b.SignerCertificate -or $a.TimeStamperCertificate -or $b.TimeStamperCertificate) { exit 1 }
            exit 0
            """);
        psi.Environment["ZENITH_VERIFY_LAUNCHER"] = launcherPath;
        psi.Environment["ZENITH_VERIFY_INSTALLER"] = installerPath;
        using var process = Process.Start(psi);
        if (process == null) return false;
        try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { /* Exited between the check and cancellation. */ }
            throw;
        }
        return process.ExitCode == 0;
    }
}
