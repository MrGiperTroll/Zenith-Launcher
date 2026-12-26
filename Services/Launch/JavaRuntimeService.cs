using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Launch;

/// <summary>
/// Locates, validates, downloads, and auto-updates local and Adoptium Java runtimes
/// while strictly honoring explicit instance/global custom and per-slot Java overrides.
/// </summary>
internal static partial class JavaRuntimeService
{
    public static async Task<string> ResolveLaunchJavaAsync(
        InstanceModel instance,
        LauncherConfigData? config,
        int requiredJava,
        string zenithRoot,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var op = instance.Operations?.Begin(PluginApi.PluginOperationKind.JavaSelect, instance.Id, instance.Version, requiredJava.ToString());
        if (op != null) requiredJava = int.Parse(op.Value);
        var explicitJava = TryResolveExplicitOrSlotJava(instance, config, requiredJava, log);
        if (explicitJava != null)
        {
            instance.Operations?.Complete(op);
            return explicitJava;
        }

        log?.Invoke($"Required Java version: {requiredJava}");
        var found = await ResolveJavaAsync(requiredJava, zenithRoot, log, cancellationToken).ConfigureAwait(false);
        if (found != null)
        {
            log?.Invoke($"Using Java: {found}");
            instance.Operations?.Complete(op);
            return found;
        }

        throw new InvalidOperationException("No suitable Java runtime found. Please install Java or set a custom path in Settings.");
    }

    public static async Task<string?> ResolveInstallerJavaAsync(
        InstanceModel instance,
        LauncherConfigData? config,
        int requiredMajor,
        string zenithRoot,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var explicitJava = TryResolveExplicitOrSlotJava(instance, config, requiredMajor, log: null);
        if (explicitJava != null)
            return explicitJava;

        return await ResolveJavaAsync(requiredMajor, zenithRoot, log, cancellationToken).ConfigureAwait(false);
    }

    private static readonly HashSet<string> AllowedJavaExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "java.exe", "javaw.exe", "java", "javaw"
    };

    internal static string ValidateJavaExecutablePath(string path, string missingError)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException(missingError);

        var trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.IsUnc))
            throw new InvalidOperationException($"Custom Java path must not be a UNC or device path: {path}");

        if (!File.Exists(trimmed))
            throw new InvalidOperationException(missingError);

        var fileName = Path.GetFileName(trimmed);
        if (!AllowedJavaExecutableNames.Contains(fileName))
            throw new InvalidOperationException($"Custom Java path must point to java or javaw executable: {path}");

        string resolved;
        try
        {
            resolved = WindowsPathSafety.ResolveFinalPathWithAncestors(trimmed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidOperationException($"Custom Java link target could not be safely resolved: {path}", ex);
        }

        if (resolved.StartsWith(@"\\", StringComparison.Ordinal) ||
            !File.Exists(resolved) ||
            !AllowedJavaExecutableNames.Contains(Path.GetFileName(resolved)))
            throw new InvalidOperationException($"Custom Java link target must point to an existing java or javaw executable: {path}");

        return trimmed;
    }

    private static string? TryResolveExplicitOrSlotJava(
        InstanceModel instance,
        LauncherConfigData? config,
        int requiredMajor,
        Action<string>? log)
    {
        // Java resolution: user-specified instance/global Java MUST be honored without overrides
        if (!string.IsNullOrWhiteSpace(instance.CustomJavaPath) &&
            (string.IsNullOrWhiteSpace(instance.JavaMode) || string.Equals(instance.JavaMode, "Custom", StringComparison.OrdinalIgnoreCase)))
        {
            var validated = ValidateJavaExecutablePath(
                instance.CustomJavaPath,
                $"Custom Java path for instance '{instance.Name}' does not exist: {instance.CustomJavaPath}");

            log?.Invoke($"Using user-specified instance Java: {validated}");
            return validated;
        }

        var effectiveJavaMode = !string.IsNullOrWhiteSpace(instance.JavaMode) ? instance.JavaMode : config?.JavaMode;
        if (string.Equals(effectiveJavaMode, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            if (config == null)
                throw new InvalidOperationException(L10n.T("mw_status_java_invalid"));
            var validated = ValidateJavaExecutablePath(config.CustomJavaPath, L10n.T("mw_status_java_invalid"));
            log?.Invoke($"Using global custom Java: {validated}");
            return validated;
        }

        if (string.Equals(effectiveJavaMode, "System", StringComparison.OrdinalIgnoreCase)
            && JavaVersionHelper.FindSystemJavaPath() is { Length: > 0 } sysJava
            && File.Exists(sysJava))
        {
            try
            {
                var validatedSystem = ValidateJavaExecutablePath(sysJava, $"System Java path does not exist: {sysJava}");
                var sysMajor = JavaVersionHelper.GetJavaMajor(validatedSystem);
                if (sysMajor > 0 && sysMajor != requiredMajor)
                {
                    log?.Invoke($"[WARN] System Java '{validatedSystem}' is Java {sysMajor}, but Java {requiredMajor} is required; falling back.");
                }
                else
                {
                    log?.Invoke($"Using system Java: {validatedSystem}");
                    return validatedSystem;
                }
            }
            catch (InvalidOperationException ex)
            {
                log?.Invoke($"[WARN] Ignoring invalid system Java path: {ex.Message}");
            }
        }

        var configuredSlot = GetConfiguredJavaSlot(config, requiredMajor);
        if (!string.IsNullOrWhiteSpace(configuredSlot) && File.Exists(configuredSlot))
        {
            try
            {
                var validatedSlot = ValidateJavaExecutablePath(
                    configuredSlot,
                    $"Configured Java {requiredMajor} path does not exist: {configuredSlot}");
                var slotMajor = JavaVersionHelper.GetJavaMajor(validatedSlot);
                if (slotMajor > 0 && slotMajor == requiredMajor)
                {
                    log?.Invoke($"Using configured Java {requiredMajor}: {validatedSlot}");
                    return validatedSlot;
                }
                log?.Invoke($"[WARN] Ignoring configured Java {requiredMajor} slot '{validatedSlot}' (detected major: {(slotMajor > 0 ? slotMajor.ToString() : "unknown")}).");
            }
            catch (InvalidOperationException ex)
            {
                log?.Invoke($"[WARN] Ignoring invalid configured Java {requiredMajor} slot: {ex.Message}");
            }
        }

        return null;
    }

    public static async Task<string?> ResolveJavaForDisplayAsync(string? instanceVersion)
    {
        var major = string.IsNullOrWhiteSpace(instanceVersion)
            ? 21
            : JavaVersionHelper.InferRequiredJavaMajor(instanceVersion);
        var slot = GetConfiguredJavaSlot(LauncherConfigData.Load(), major);
        if (!string.IsNullOrWhiteSpace(slot) && File.Exists(slot))
        {
            try
            {
                return ValidateJavaExecutablePath(slot, $"Configured Java {major} path does not exist: {slot}");
            }
            catch (InvalidOperationException ex)
            {
                LauncherLog.Warn($"Ignoring invalid configured Java {major} slot for display: {ex.Message}");
            }
        }
        return await FindLocalJavaAsync(major, ZenithPaths.AppDataDir).ConfigureAwait(false);
    }

    public static string? GetConfiguredJavaSlot(LauncherConfigData? cfg, int major)
    {
        if (cfg == null) return null;
        return major switch
        {
            25 => cfg.Java25Path,
            21 => cfg.Java21Path,
            17 => cfg.Java17Path,
            16 => cfg.Java16Path,
            11 => cfg.Java11Path,
            8 => cfg.Java8Path,
            _ => null
        };
    }

    public static async Task<bool> TryFindJavaAsync(int requiredMajor, CancellationToken cancellationToken = default)
    {
        return await TryFindSystemJavaExecutableAsync(requiredMajor, cancellationToken).ConfigureAwait(false) != null;
    }

    internal static async Task<string?> TryFindSystemJavaExecutableAsync(int requiredMajor, CancellationToken cancellationToken = default)
    {
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            var javaHomeExe = Path.Combine(javaHome, "bin", "java.exe");
            if (File.Exists(javaHomeExe) && await CheckJavaVersionAsync(javaHomeExe, requiredMajor, cancellationToken).ConfigureAwait(false))
                return javaHomeExe;
        }

        return await TryFindPathJavaExecutableAsync(requiredMajor, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> TryFindPathJavaExecutableAsync(int requiredMajor, CancellationToken cancellationToken = default)
    {
        var whereOutput = await RunProcessOutputWithTimeoutAsync("where", "java", readStandardError: false, timeoutMs: 3000, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(whereOutput)) return null;

        foreach (var line in whereOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = line.Trim();
            if (!string.IsNullOrWhiteSpace(candidate) &&
                File.Exists(candidate) &&
                await CheckJavaVersionAsync(candidate, requiredMajor, cancellationToken).ConfigureAwait(false))
            {
                return candidate;
            }
        }

        return null;
    }

    public static Task RunJavaInstallerAsync(
        string javaExe,
        string arguments,
        Action<string>? log,
        int timeoutSec = 180,
        CancellationToken cancellationToken = default)
        => RunJavaInstallerCoreAsync(javaExe, arguments, argumentList: null, log, timeoutSec, cancellationToken);

    public static Task RunJavaInstallerAsync(
        string javaExe,
        IReadOnlyList<string> arguments,
        Action<string>? log,
        int timeoutSec = 180,
        CancellationToken cancellationToken = default)
        => RunJavaInstallerCoreAsync(javaExe, rawArguments: null, arguments, log, timeoutSec, cancellationToken);

    private static async Task RunJavaInstallerCoreAsync(
        string javaExe,
        string? rawArguments,
        IReadOnlyList<string>? argumentList,
        Action<string>? log,
        int timeoutSec,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var displayArgs = argumentList != null ? string.Join(' ', argumentList) : (rawArguments ?? string.Empty);
        log?.Invoke($"Running: {javaExe} {displayArgs}");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startInfo = new ProcessStartInfo
        {
            FileName = javaExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (argumentList != null)
        {
            foreach (var arg in argumentList)
                startInfo.ArgumentList.Add(arg);
        }
        else
        {
            startInfo.Arguments = rawArguments ?? string.Empty;
        }
        using var proc = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        proc.OutputDataReceived += (s, e) => { if (e.Data != null) log?.Invoke($"[INSTALLER] {e.Data}"); };
        proc.ErrorDataReceived += (s, e) => { if (e.Data != null) log?.Invoke($"[INSTALLER ERR] {e.Data}"); };
        proc.Exited += (s, e) => tcs.TrySetResult(true);

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using (cts.Token.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            tcs.TrySetCanceled(cts.Token);
        }))
        {
            try
            {
                await tcs.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"Java installer timed out after {timeoutSec} seconds.");
            }
        }

        if (!proc.HasExited) proc.WaitForExit(5000);
        if (proc.ExitCode != 0)
            throw new Exception($"Java installer exited with code {proc.ExitCode}. See logs for details.");
    }

    private static async Task<string?> RunProcessOutputWithTimeoutAsync(
        string fileName,
        string arguments,
        bool readStandardError,
        int timeoutMs = 3000,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = !readStandardError,
                    RedirectStandardError = readStandardError,
                    CreateNoWindow = true
                }
            };
            if (!proc.Start()) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeoutMs);

            var readTask = readStandardError
                ? proc.StandardError.ReadToEndAsync(timeoutCts.Token)
                : proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);

            try
            {
                var output = await readTask.ConfigureAwait(false);
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                return proc.ExitCode == 0 ? output : null;
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                if (cancellationToken.IsCancellationRequested)
                    throw;
                return null;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    internal static async Task<string?> FindLocalJavaAsync(int major, string zenithRoot, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var javaDir = Path.Combine(zenithRoot, "runtime");
        Directory.CreateDirectory(javaDir);

        var candidates = new List<string>();
        foreach (var pattern in RuntimeDirPatterns(major))
        {
            foreach (var dir in Directory.GetDirectories(javaDir, pattern, SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!JavaVersionHelper.IsValidJavaHome(dir)) continue;

                var javaw = Path.Combine(dir, "bin", "javaw.exe");
                var javaExe = Path.Combine(dir, "bin", "java.exe");
                var preferred = File.Exists(javaw) ? javaw : (File.Exists(javaExe) ? javaExe : null);
                if (preferred == null || candidates.Contains(preferred)) continue;

                var peMajor = JavaVersionHelper.GetJavaMajor(preferred);
                if (peMajor > 0 && peMajor != major) continue;

                if (await CheckJavaVersionAsync(preferred, major, cancellationToken).ConfigureAwait(false))
                    candidates.Add(preferred);
            }
        }

        if (candidates.Count > 0)
        {
            var best = candidates
                .OrderBy(c => JavaVersionHelper.IsVulnerableToJava4Shell(c, out _, out _, out _) ? 1 : 0)
                .ThenByDescending(c => JavaVersionHelper.GetJavaFileVersion(c), Comparer<string>.Create(JavaVersionHelper.CompareVersions))
                .FirstOrDefault();
            if (best != null) return best;
        }

        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrEmpty(javaHome))
        {
            var jh = Path.Combine(javaHome, "bin", "javaw.exe");
            if (File.Exists(jh) && await CheckJavaVersionAsync(jh, major, cancellationToken).ConfigureAwait(false)) return jh;
            jh = Path.Combine(javaHome, "bin", "java.exe");
            if (File.Exists(jh) && await CheckJavaVersionAsync(jh, major, cancellationToken).ConfigureAwait(false)) return jh;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var vendorBases = new[]
        {
            Path.Combine(programFiles, "Eclipse Adoptium"),
            Path.Combine(programFiles, "Java"),
            Path.Combine(programFiles, "Amazon Corretto"),
            Path.Combine(programFiles, "Zulu"),
            Path.Combine(programFiles, "BellSoft"),
            Path.Combine(programFiles, "Microsoft"),
            Path.Combine(programFilesX86, "Eclipse Adoptium"),
            Path.Combine(programFilesX86, "Java")
        };

        var searchPatterns = new[] { $"jdk-{major}*", $"jdk{major}*", $"*jdk*{major}*", $"*jre*{major}*" };
        foreach (var vBase in vendorBases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(vBase)) continue;
            foreach (var pattern in searchPatterns)
            {
                string[] dirs;
                try
                {
                    dirs = Directory.GetDirectories(vBase, pattern, SearchOption.TopDirectoryOnly);
                }
                catch
                {
                    continue;
                }

                foreach (var dir in dirs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var jw = Path.Combine(dir, "bin", "javaw.exe");
                    if (File.Exists(jw) && await CheckJavaVersionAsync(jw, major, cancellationToken).ConfigureAwait(false)) return jw;
                    var je = Path.Combine(dir, "bin", "java.exe");
                    if (File.Exists(je) && await CheckJavaVersionAsync(je, major, cancellationToken).ConfigureAwait(false)) return je;
                }
            }
        }

        return await TryFindPathJavaExecutableAsync(major, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> CheckJavaVersionAsync(string javaPath, int requiredMajor, CancellationToken cancellationToken = default)
    {
        var probePath = javaPath;
        if (probePath.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.GetDirectoryName(probePath);
            if (!string.IsNullOrEmpty(dir))
            {
                var consoleExe = Path.Combine(dir, "java.exe");
                if (File.Exists(consoleExe))
                    probePath = consoleExe;
            }
        }

        var output = await RunProcessOutputWithTimeoutAsync(probePath, "-version", readStandardError: true, timeoutMs: 3000, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(output)) return false;

        var m = Regex.Match(output, "version \"([^\"]+)\"");
        if (!m.Success) return false;
        var verMatch = Regex.Match(m.Groups[1].Value, @"^(?:1\.)?(\d+)");
        return verMatch.Success && int.TryParse(verMatch.Groups[1].Value, out var actualMajor) && actualMajor == requiredMajor;
    }

    private static string[] RuntimeDirPatterns(int major) => new[]
    {
        $"jdk-{major}*",
        $"jdk{major}u*",
    };

    private static string? SelectBestRuntimeDir(IEnumerable<string> dirs, string? preferredReleaseName = null)
    {
        var list = dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.IsNullOrEmpty(preferredReleaseName))
        {
            var exact = list.FirstOrDefault(d => Path.GetFileName(d).Contains(preferredReleaseName, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
        }

        return list
            .OrderBy(d =>
            {
                var exe = Path.Combine(d, "bin", "javaw.exe");
                if (!File.Exists(exe)) exe = Path.Combine(d, "bin", "java.exe");
                return File.Exists(exe) && JavaVersionHelper.IsVulnerableToJava4Shell(exe, out _, out _, out _) ? 1 : 0;
            })
            .ThenByDescending(d =>
            {
                var exe = Path.Combine(d, "bin", "javaw.exe");
                if (!File.Exists(exe)) exe = Path.Combine(d, "bin", "java.exe");
                return File.Exists(exe) ? JavaVersionHelper.GetJavaFileVersion(exe) : d;
            }, Comparer<string>.Create(JavaVersionHelper.CompareVersions))
            .FirstOrDefault();
    }
}
