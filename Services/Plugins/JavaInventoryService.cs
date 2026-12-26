using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Discovers locally installed Java runtimes across Zenith runtime cache, configured slots,
/// JAVA_HOME, PATH, vendor installations, and Windows Registry, and downloads Adoptium JDK builds.
/// </summary>
public sealed class JavaInventoryService : IPluginJavaService
{
    private static readonly Regex JavaVersionLineRegex = new(@"^JAVA_VERSION\s*=\s*""([^""]+)""", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex OsArchLineRegex = new(@"^OS_ARCH\s*=\s*""([^""]+)""", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly int[] RegistryMajors = { 25, 21, 17, 11, 8 };

    private readonly string _zenithRoot;
    private readonly Func<LauncherConfigData?> _getConfig;

    public JavaInventoryService(string? zenithRoot = null, Func<LauncherConfigData?>? getConfig = null)
    {
        _zenithRoot = string.IsNullOrWhiteSpace(zenithRoot) ? ZenithPaths.AppDataDir : zenithRoot;
        _getConfig = getConfig ?? LauncherConfigData.Load;
    }

    public int GetRecommendedMajor(string? gameVersion)
        => JavaVersionHelper.InferRequiredJavaMajor(gameVersion ?? string.Empty);

    public async Task<IReadOnlyList<PluginJavaInstallation>> ListInstalledAsync(CancellationToken ct = default)
    {
        return await Task.Run(() => ScanInstalledRuntimes(ct), ct).ConfigureAwait(false);
    }

    public async Task<PluginJavaDownloadResult> DownloadAdoptiumAsync(
        int majorVersion,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (majorVersion <= 0)
        {
            return new PluginJavaDownloadResult
            {
                Success = false,
                MajorVersion = majorVersion,
                Error = "Java major version must be positive."
            };
        }

        ct.ThrowIfCancellationRequested();
        var logMessages = new List<string>();
        bool ok = await JavaRuntimeService.DownloadJavaRuntimeAsync(
            majorVersion,
            _zenithRoot,
            msg => { lock (logMessages) logMessages.Add(msg); },
            forceRedownload: false,
            progress: progress,
            cancellationToken: ct).ConfigureAwait(false);

        if (!ok)
        {
            return new PluginJavaDownloadResult
            {
                Success = false,
                MajorVersion = majorVersion,
                Error = logMessages.LastOrDefault() ?? $"Failed to download Java {majorVersion}."
            };
        }

        var installed = ScanInstalledRuntimes(ct)
            .Where(j => j.MajorVersion == majorVersion && j.IsValid)
            .OrderByDescending(j => j.Source == "ZenithRuntime")
            .FirstOrDefault();

        return new PluginJavaDownloadResult
        {
            Success = installed != null,
            MajorVersion = majorVersion,
            JavaPath = installed?.Path,
            Error = installed == null ? $"Java {majorVersion} downloaded, but executable could not be located." : null
        };
    }

    private IReadOnlyList<PluginJavaInstallation> ScanInstalledRuntimes(CancellationToken ct)
    {
        var seen = new Dictionary<string, PluginJavaInstallation>(StringComparer.OrdinalIgnoreCase);

        void TryAddCandidate(string exePath, string source)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return;

            string fullPath;
            try { fullPath = Path.GetFullPath(exePath); }
            catch { return; }

            if (seen.ContainsKey(fullPath))
                return;

            var binDir = Path.GetDirectoryName(fullPath);
            var homeDir = string.IsNullOrEmpty(binDir) ? null : Path.GetDirectoryName(binDir);
            var (releaseVer, releaseMajor, releaseArch) = ReadReleaseFileMetadata(homeDir);

            int major = JavaVersionHelper.GetJavaMajor(fullPath);
            if (major <= 0)
                major = releaseMajor;

            var versionText = JavaVersionHelper.GetJavaFileVersion(fullPath);
            if (string.IsNullOrWhiteSpace(versionText))
                versionText = releaseVer;

            var arch = DetectArchitecture(releaseArch, fullPath);
            var isValid = JavaVersionHelper.IsValidJavaHome(homeDir);
            var isVulnerable = JavaVersionHelper.IsVulnerableToJava4Shell(fullPath, out _, out _, out _);

            seen[fullPath] = new PluginJavaInstallation
            {
                Path = fullPath,
                MajorVersion = major,
                VersionText = versionText,
                Architecture = arch,
                Source = source,
                IsValid = isValid,
                IsVulnerable = isVulnerable
            };
        }

        void TryAddJavaHome(string? homeDir, string source)
        {
            if (string.IsNullOrWhiteSpace(homeDir) || !Directory.Exists(homeDir))
                return;

            var javaw = Path.Combine(homeDir, "bin", "javaw.exe");
            if (File.Exists(javaw)) { TryAddCandidate(javaw, source); return; }

            var javaExe = Path.Combine(homeDir, "bin", "java.exe");
            if (File.Exists(javaExe)) { TryAddCandidate(javaExe, source); return; }

            var unixJava = Path.Combine(homeDir, "bin", "java");
            if (File.Exists(unixJava)) TryAddCandidate(unixJava, source);
        }

        // 1. Zenith runtime directory
        var runtimeDir = Path.Combine(_zenithRoot, "runtime");
        if (Directory.Exists(runtimeDir))
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(runtimeDir, "*", SearchOption.TopDirectoryOnly))
                    TryAddJavaHome(dir, "ZenithRuntime");
            }
            catch { }
        }

        // 2. Configured slots
        var cfg = _getConfig();
        if (cfg != null)
        {
            TryAddCandidate(cfg.CustomJavaPath, "ConfiguredSlot");
            TryAddCandidate(cfg.Java25Path, "ConfiguredSlot");
            TryAddCandidate(cfg.Java21Path, "ConfiguredSlot");
            TryAddCandidate(cfg.Java17Path, "ConfiguredSlot");
            TryAddCandidate(cfg.Java8Path, "ConfiguredSlot");
        }

        // 3. JAVA_HOME & PATH
        TryAddJavaHome(Environment.GetEnvironmentVariable("JAVA_HOME"), "JavaHome");
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var rawDir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var dir = rawDir.Trim().Trim('"');
                if (dir.Length == 0 || !Directory.Exists(dir)) continue;
                var javaw = Path.Combine(dir, "javaw.exe");
                if (File.Exists(javaw)) { TryAddCandidate(javaw, "SystemPath"); continue; }
                var javaExe = Path.Combine(dir, "java.exe");
                if (File.Exists(javaExe)) TryAddCandidate(javaExe, "SystemPath");
            }
            catch { }
        }

        // 4. Common vendor directories
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var vendorBases = new[]
        {
            Path.Combine(programFiles, "Eclipse Adoptium"),
            Path.Combine(programFiles, "Java"),
            Path.Combine(programFiles, "Amazon Corretto"),
            Path.Combine(programFiles, "Zulu"),
            Path.Combine(programFiles, "BellSoft"),
            Path.Combine(programFiles, "Microsoft"),
            Path.Combine(programFiles, "Semeru"),
            Path.Combine(programFilesX86, "Eclipse Adoptium"),
            Path.Combine(programFilesX86, "Java"),
            Path.Combine(userProfile, ".jdks")
        };

        foreach (var vBase in vendorBases)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(vBase) || !Directory.Exists(vBase))
                continue;
            try
            {
                foreach (var dir in Directory.GetDirectories(vBase, "*", SearchOption.TopDirectoryOnly))
                    TryAddJavaHome(dir, "VendorDir");
            }
            catch { }
        }

        // 5. Windows Registry
        if (OperatingSystem.IsWindows())
            ScanWindowsRegistry(TryAddJavaHome, ct);

        return seen.Values
            .OrderByDescending(j => j.MajorVersion)
            .ThenByDescending(j => j.IsValid)
            .ThenByDescending(j => string.Equals(j.Source, "ZenithRuntime", StringComparison.Ordinal))
            .ThenBy(j => j.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ScanWindowsRegistry(Action<string?, string> addJavaHome, CancellationToken ct)
    {
        try
        {
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                using var lm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view);
                foreach (var major in RegistryMajors)
                {
                    ct.ThrowIfCancellationRequested();
                    string[] subKeys =
                    {
                        $@"SOFTWARE\JavaSoft\JDK\{major}",
                        $@"SOFTWARE\JavaSoft\Java Development Kit\{major}",
                        $@"SOFTWARE\JavaSoft\JRE\{major}",
                        $@"SOFTWARE\JavaSoft\Java Runtime Environment\{major}",
                        $@"SOFTWARE\Eclipse Adoptium\JDK\{major}",
                        $@"SOFTWARE\Eclipse Adoptium\JRE\{major}",
                        $@"SOFTWARE\AdoptOpenJDK\JDK\{major}",
                        $@"SOFTWARE\Microsoft\JDK\{major}"
                    };
                    foreach (var sub in subKeys)
                    {
                        using var key = lm.OpenSubKey(sub);
                        var home = key?.GetValue("JavaHome") as string ?? key?.GetValue("Path") as string;
                        addJavaHome(home, "Registry");
                    }
                }
            }
        }
        catch { }
    }

    private static (string Version, int Major, string Arch) ReadReleaseFileMetadata(string? homeDir)
    {
        if (string.IsNullOrWhiteSpace(homeDir))
            return (string.Empty, 0, string.Empty);

        try
        {
            var releasePath = Path.Combine(homeDir, "release");
            if (!File.Exists(releasePath))
                return (string.Empty, 0, string.Empty);

            var content = File.ReadAllText(releasePath);
            var ver = JavaVersionLineRegex.Match(content) is { Success: true } vm ? vm.Groups[1].Value.Trim() : string.Empty;
            var arch = OsArchLineRegex.Match(content) is { Success: true } am ? am.Groups[1].Value.Trim() : string.Empty;
            int major = ParseMajorFromVersionString(ver);
            return (ver, major, arch);
        }
        catch
        {
            return (string.Empty, 0, string.Empty);
        }
    }

    private static int ParseMajorFromVersionString(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return 0;
        var parts = version.Split('.', '_', '-');
        if (parts.Length >= 2 && parts[0] == "1" && int.TryParse(parts[1], out var legacy))
            return legacy;
        return int.TryParse(parts[0], out var modern) ? modern : 0;
    }

    private static string DetectArchitecture(string releaseArch, string exePath)
    {
        if (!string.IsNullOrWhiteSpace(releaseArch))
        {
            return releaseArch.ToLowerInvariant() switch
            {
                "amd64" or "x86_64" or "x64" => "x64",
                "aarch64" or "arm64" => "arm64",
                "x86" or "i386" or "i686" => "x86",
                _ => releaseArch
            };
        }

        // Fast PE machine inspection fallback on Windows binaries
        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> buf = stackalloc byte[512];
            int read = fs.Read(buf);
            if (read >= 64 && buf[0] == 'M' && buf[1] == 'Z')
            {
                int peOffset = BitConverter.ToInt32(buf[60..64]);
                if (peOffset > 0 && peOffset + 6 <= read && buf[peOffset] == 'P' && buf[peOffset + 1] == 'E')
                {
                    ushort machine = BitConverter.ToUInt16(buf[(peOffset + 4)..(peOffset + 6)]);
                    return machine switch
                    {
                        0x8664 => "x64",
                        0xAA64 => "arm64",
                        0x014C => "x86",
                        _ => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
                    };
                }
            }
        }
        catch { }

        return RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
    }
}
