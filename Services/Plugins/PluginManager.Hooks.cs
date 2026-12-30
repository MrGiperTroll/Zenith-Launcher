using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

public sealed partial class PluginManager
{
    private static readonly string[] AdvancedJvmPrefixes =
    [
        "-javaagent",
        "-agentlib",
        "-agentpath",
        "-xx:onerror",
        "-xx:onoutofmemoryerror",
        "-xbootclasspath",
        "-xlog:",
        "-classpath",
        "--class-path",
        "--module-path",
        "--upgrade-module-path",
        "--patch-module",
        "-xx:flags=",
        "-xx:compilecommandfile=",
        "-xx:errorfile=",
        "-xx:+heapdumponoutofmemoryerror",
        "-xx:heapdumppath",
        "-xx:logfile",
        "-xx:archiveclassesatexit=",
        "-xx:sharedarchivefile=",
        "-xx:+unlockdiagnosticvmoptions",
        "-xx:diagnosticcommand=",
        "-djava.library.path",
        "-dorg.lwjgl.librarypath",
        "-djava.system.class.loader",
        "-djavax.net.ssl.truststore",
        "-djava.security.",
        "-djava.ext.dirs",
        "-djava.endorsed.dirs",
        "-djava.util.logging.config.",
        "-dfabric.addmods",
        "-dfabric.modsfolder",
        "-dlog4j.configurationfile",
        "-dlog4j2.",
        "-dorg.apache.logging.log4j.configurationfile",
        "-djava.rmi.server.codebase",
        "-dcom.sun.jndi.",
        "-dcom.sun.jndi.ldap.",
        "-dcom.sun.jndi.cosnaming.",
        "-dcom.sun.jndi.rmi.object.trusturlcodebase",
        "-dhttp.proxy",
        "-dhttps.proxy",
        "-dsocksproxy",
        "-xloggc:",
        "-xx:+startattachlistener",
        "-xx:startflightrecording",
        "-xx:flightrecorderoptions",
        "-xx:dumploadedclasslist",
        "-xx:compilecommand",
        "-xshare:dump"
    ];

    private static readonly string[] RestrictedGameFlags =
    [
        "--gamedir",
        "--assetsdir",
        "--accesstoken",
        "--userproperties",
        "--tweakclass",
        "--clientid",
        "--xuid",
        "--uuid"
    ];

    private static readonly string[] SensitiveEnvVars =
    [
        "JAVA_TOOL_OPTIONS",
        "_JAVA_OPTIONS",
        "JDK_JAVA_OPTIONS",
        "LD_PRELOAD",
        "DYLD_INSERT_LIBRARIES",
        "LD_LIBRARY_PATH",
        "PATH",
        "PATHEXT",
        "COMSPEC",
        "WINDIR",
        "SYSTEMROOT",
        "APPDATA",
        "LOCALAPPDATA",
        "USERPROFILE",
        "HOME",
        "JAVA_HOME",
        "JRE_HOME",
        "JDK_HOME",
        "TEMP",
        "TMP",
        "TMPDIR",
        "COR_ENABLE_PROFILING",
        "COR_PROFILER",
        "CORECLR_ENABLE_PROFILING",
        "CORECLR_PROFILER",
        "DOTNET_STARTUP_HOOKS",
        "CLASSPATH",
        "LD_AUDIT",
        "DYLD_LIBRARY_PATH",
        "OPENJ9_JAVA_OPTIONS",
        "IBM_JAVA_OPTIONS",
        "HTTP_PROXY",
        "HTTPS_PROXY",
        "ALL_PROXY"
    ];

    public async Task<BeforeLaunchResult> InvokeBeforeGameLaunchAsync(InstanceModel instance, CancellationToken ct = default)
    {
        var active = SnapshotActiveEntries();
        if (active.Count == 0)
            return BeforeLaunchResult.AllowedEmpty;

        var combinedArgs = new List<string>();
        var combinedEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var combinedGameArgs = new List<string>();
        bool cancelled = false;
        string? cancelReason = null;
        var instanceInfo = PluginInstanceMapper.FromModel(instance);

        foreach (var (pinnedId, plugin) in active)
        {
            ct.ThrowIfCancellationRequested();
            var perPluginCtx = new BeforeLaunchContext { Instance = instanceInfo };

            try
            {
                await plugin.InvokeBeforeGameLaunchAsync(perPluginCtx, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(pinnedId, ex);
                continue;
            }

            var hasJvmAdvanced = plugin.Manifest.RuntimeKind == PluginRuntimeKind.ManagedDll ||
                                 IsPermissionGranted(pinnedId, PluginPermissions.JvmAdvanced);

            foreach (var rawArg in perPluginCtx.ExtraJvmArgs)
            {
                if (string.IsNullOrWhiteSpace(rawArg))
                    continue;

                var trimmed = rawArg.Trim();
                if (IsAdvancedJvmArg(trimmed))
                {
                    if (hasJvmAdvanced)
                    {
                        combinedArgs.Add(trimmed);
                        RecordAudit(pinnedId, "jvm.advanced", $"Added '{trimmed}'", PluginAuditOutcome.Allowed);
                    }
                    else
                    {
                        RecordAudit(
                            pinnedId,
                            "jvm.filter",
                            $"Filtered '{trimmed}' (missing {PluginPermissions.JvmAdvanced})",
                            PluginAuditOutcome.Filtered);
                    }
                }
                else
                {
                    combinedArgs.Add(trimmed);
                }
            }

            foreach (var (rawKey, rawVal) in perPluginCtx.EnvVars)
            {
                if (string.IsNullOrWhiteSpace(rawKey))
                    continue;

                var trimmedKey = rawKey.Trim();
                if (IsSensitiveEnvVar(trimmedKey))
                {
                    if (hasJvmAdvanced)
                    {
                        combinedEnv[trimmedKey] = rawVal ?? string.Empty;
                        RecordAudit(pinnedId, "env.advanced", $"Set '{trimmedKey}'", PluginAuditOutcome.Allowed);
                    }
                    else
                    {
                        RecordAudit(
                            pinnedId,
                            "env.filter",
                            $"Filtered '{trimmedKey}' (missing {PluginPermissions.JvmAdvanced})",
                            PluginAuditOutcome.Filtered);
                    }
                }
                else
                {
                    combinedEnv[trimmedKey] = rawVal ?? string.Empty;
                }
            }

            var filteredGameArgs = FilterGameArgs(
                perPluginCtx.GameArgs,
                hasJvmAdvanced,
                onAllowed: arg => RecordAudit(pinnedId, "gamearg.advanced", $"Added '{arg}'", PluginAuditOutcome.Allowed),
                onFiltered: msg => RecordAudit(pinnedId, "gamearg.filter", msg, PluginAuditOutcome.Filtered));
            combinedGameArgs.AddRange(filteredGameArgs);

            if (perPluginCtx.Cancel)
            {
                cancelled = true;
                cancelReason = perPluginCtx.CancelReason;
                RecordAudit(
                    pinnedId,
                    "launch.cancel",
                    string.IsNullOrWhiteSpace(cancelReason) ? "Cancelled launch" : cancelReason!,
                    PluginAuditOutcome.Filtered);
                break;
            }
        }

        return new BeforeLaunchResult(
            cancelled,
            cancelReason,
            combinedArgs.AsReadOnly(),
            combinedEnv,
            combinedGameArgs.AsReadOnly());
    }

    public static bool IsAdvancedJvmArg(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
            return false;

        // Evaluate the same decoded tokens that LaunchService passes to Java. Keep the
        // conservative legacy treatment of quoted/combined hook values as well.
        try
        {
            foreach (var decoded in JvmArgsValidator.SplitArgs(arg))
            {
                var normalized = StripOuterQuotes(decoded).ToLowerInvariant();
                if (MatchesAdvancedPrefix(normalized))
                    return true;
                foreach (var part in normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    if (MatchesAdvancedPrefix(StripOuterQuotes(part)))
                        return true;
            }
        }
        catch (FormatException)
        {
            // Do not grant implicit permission for an ambiguous hook value.
            return true;
        }

        return false;
    }

    internal static bool HasControlChars(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;
        foreach (var ch in value)
        {
            if (ch < 0x20 || ch == 0x7F)
                return true;
        }
        return false;
    }

    internal static List<string> FilterGameArgs(
        IEnumerable<string> rawArgs,
        bool allowAdvanced,
        Action<string>? onAllowed = null,
        Action<string>? onFiltered = null)
    {
        var output = new List<string>();
        bool skipNextGameArg = false;
        foreach (var rawGameArg in rawArgs)
        {
            if (string.IsNullOrWhiteSpace(rawGameArg))
                continue;

            var trimmed = rawGameArg.Trim();
            if (HasControlChars(trimmed))
            {
                onFiltered?.Invoke("Filtered game argument containing control characters");
                continue;
            }

            if (skipNextGameArg)
            {
                skipNextGameArg = false;
                if (!StripOuterQuotes(trimmed).StartsWith('-'))
                {
                    onFiltered?.Invoke($"Filtered value '{trimmed}' (missing {PluginPermissions.JvmAdvanced})");
                    continue;
                }
            }

            bool isRestricted = IsRestrictedGameArg(trimmed, out var consumesNext);
            if (!isRestricted && trimmed.Any(char.IsWhiteSpace))
            {
                var parts = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (IsRestrictedGameArg(parts[i], out var partConsumesNext))
                    {
                        isRestricted = true;
                        consumesNext = partConsumesNext && i == parts.Length - 1;
                        break;
                    }
                }
            }

            if (isRestricted)
            {
                if (allowAdvanced)
                {
                    output.Add(trimmed);
                    onAllowed?.Invoke(trimmed);
                }
                else
                {
                    skipNextGameArg = consumesNext;
                    onFiltered?.Invoke($"Filtered '{trimmed}' (missing {PluginPermissions.JvmAdvanced})");
                }
            }
            else
            {
                output.Add(trimmed);
            }
        }
        return output;
    }

    internal static bool IsRestrictedGameArg(string arg, out bool consumesNextValue)
    {
        consumesNextValue = false;
        if (string.IsNullOrWhiteSpace(arg))
            return false;

        var normalized = StripOuterQuotes(arg).ToLowerInvariant();
        foreach (var flag in RestrictedGameFlags)
        {
            if (string.Equals(normalized, flag, StringComparison.Ordinal))
            {
                consumesNextValue = true;
                return true;
            }

            if (normalized.StartsWith(flag, StringComparison.Ordinal) &&
                normalized.Length > flag.Length &&
                (normalized[flag.Length] == '=' || char.IsWhiteSpace(normalized[flag.Length])))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripOuterQuotes(string value)
    {
        var s = value.Trim();
        while (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            s = s[1..^1].Trim();
        return s.TrimStart('"', '\'');
    }

    private static bool MatchesAdvancedPrefix(string tokenLower)
    {
        if (tokenLower.StartsWith('@'))
            return true;

        if (string.Equals(tokenLower, "-dlog4j2.formatmsgnolookups=true", StringComparison.Ordinal))
            return false;

        if (tokenLower is "-cp" or "-p" ||
            tokenLower.StartsWith("-cp=", StringComparison.Ordinal) ||
            tokenLower.StartsWith("-p=", StringComparison.Ordinal))
            return true;

        foreach (var prefix in AdvancedJvmPrefixes)
        {
            if (tokenLower.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool IsSensitiveEnvVar(string key) =>
        SensitiveEnvVars.Any(s => string.Equals(s, key, StringComparison.OrdinalIgnoreCase));

    public Task InvokeGameLaunchedAsync(InstanceModel instance) => InvokeGameLaunchedAsync(instance, "");

    internal Task InvokeGameLaunchedAsync(InstanceModel instance, string sessionId)
    {
        if (_isDisposed) return Task.CompletedTask;
        _launchTimestamps[sessionId.Length == 0 ? instance.Id : sessionId] = DateTime.UtcNow;
        var info = PluginInstanceMapper.FromModel(instance, sessionId);
        return _delivery.Barrier(() => DispatchToActiveAsync(plugin => plugin.InvokeGameLaunchedAsync(info)));
    }

    public Task InvokeGameExitedAsync(InstanceModel instance, int exitCode) => InvokeGameExitedAsync(instance, exitCode, "", null);

    internal Task InvokeGameExitedAsync(InstanceModel instance, int exitCode, string sessionId, string[]? tail, bool userStopped = false)
    {
        var hadLaunchTimestamp = _launchTimestamps.TryRemove(sessionId.Length == 0 ? instance.Id : sessionId, out var sessionStartUtc);
        var effectiveStartUtc = hadLaunchTimestamp ? sessionStartUtc : DateTime.UtcNow.AddMinutes(-5);
        var scanSessionArtifacts = exitCode != 0 || hadLaunchTimestamp;

        if (SnapshotActiveEntries().Count == 0)
            return Task.CompletedTask;

        var info = PluginInstanceMapper.FromModel(instance, sessionId);
        var exitInfo = new PluginGameExitInfo
        {
            Instance = info,
            UserStopped = userStopped,
            ExitCode = exitCode,
            TailLogs = tail ?? ReadInstanceTailLogs(instance.Id, 120),
            CrashReportPath = scanSessionArtifacts ? FindRecentCrashReportPath(instance.Path, effectiveStartUtc) : null,
            LatestLogPath = ResolveLatestLogPath(instance.Path, sessionId.Length > 0 && hadLaunchTimestamp ? sessionStartUtc : null),
            JvmErrorLogPath = scanSessionArtifacts ? FindRecentJvmErrorLogPath(instance.Path, effectiveStartUtc) : null
        };

        return _delivery.Barrier(() => DispatchToActiveAsync(plugin => plugin.InvokeGameExitedAsync(exitInfo)));
    }

    public void InvokeLogReceived(string line) =>
        InvokeGameLog(new PluginLogEntry("", "", DateTimeOffset.UtcNow, "launcher", line));

    public void InvokeGameLog(PluginLogEntry entry) => _delivery.Post(entry);

    private void DeliverLog(PluginLogEntry entry)
    {
        List<(string PinnedId, IPluginInstance Instance)> active;
        lock (_stateLock)
        {
            if (_loadedInstances.Count == 0)
                return;
            active = _loadedInstances
                .Where(kv => kv.Value.SubscribesToLogReceived)
                .Select(kv => (kv.Key, kv.Value))
                .ToList();
        }

        foreach (var (pinnedId, plugin) in active)
        {
            try
            {
                plugin.InvokeGameLog(entry);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(pinnedId, ex);
            }
        }
    }

    public Task InvokeInstanceCreatedAsync(InstanceModel instance)
    {
        var info = PluginInstanceMapper.FromModel(instance);
        return DispatchToActiveAsync(plugin => plugin.InvokeInstanceCreatedAsync(info));
    }

    public Task InvokeInstanceDeletedAsync(string instanceId) =>
        DispatchToActiveAsync(plugin => plugin.InvokeInstanceDeletedAsync(instanceId));

    public Task InvokeInstanceSelectedAsync(InstanceModel? instance)
    {
        var info = instance == null ? null : PluginInstanceMapper.FromModel(instance);
        return DispatchToActiveAsync(plugin => plugin.InvokeInstanceSelectedAsync(info));
    }

    public Task InvokeThemeChangedAsync(string accentHex) =>
        DispatchToActiveAsync(plugin => plugin.InvokeThemeChangedAsync(accentHex));

    public Task InvokeLanguageChangedAsync(string languageCode) =>
        DispatchToActiveAsync(plugin => plugin.InvokeLanguageChangedAsync(languageCode));

    private List<(string PinnedId, IPluginInstance Instance)> SnapshotActiveEntries()
    {
        lock (_stateLock)
        {
            return _loadedInstances.Select(kv => (kv.Key, kv.Value)).ToList();
        }
    }

    private async Task DispatchToActiveAsync(Func<IPluginInstance, Task> invoke)
    {
        var active = SnapshotActiveEntries();
        if (active.Count == 0)
            return;

        foreach (var (pinnedId, plugin) in active)
        {
            try
            {
                await invoke(plugin);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(pinnedId, ex);
            }
        }
    }

    private static IReadOnlyList<string> ReadInstanceTailLogs(string instanceId, int maxLines)
    {
        try
        {
            var logPath = Path.Combine(ZenithPaths.AppDataDir, "logs", $"instance_{instanceId}.log");
            if (!File.Exists(logPath))
                return Array.Empty<string>();

            var lines = new Queue<string>(maxLines);
            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (lines.Count == maxLines)
                    lines.Dequeue();
                lines.Enqueue(line);
            }

            return lines.ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string? FindRecentCrashReportPath(string? instancePath, DateTime sessionStartUtc)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instancePath))
                return null;

            var crashDir = Path.Combine(instancePath, "crash-reports");
            if (!Directory.Exists(crashDir))
                return null;

            var thresholdUtc = sessionStartUtc.AddSeconds(-5);
            return Directory.EnumerateFiles(crashDir, "*.txt", SearchOption.TopDirectoryOnly)
                .Select(p => new FileInfo(p))
                .Where(fi => fi.LastWriteTimeUtc >= thresholdUtc)
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .Select(fi => fi.FullName)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveLatestLogPath(string? instancePath, DateTime? startedUtc)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instancePath))
                return null;

            var latestPath = Path.Combine(instancePath, "logs", "latest.log");
            if (!File.Exists(latestPath) || (startedUtc.HasValue && File.GetLastWriteTimeUtc(latestPath) < startedUtc.Value))
                return null;
            return Path.GetFullPath(latestPath);
        }
        catch
        {
            return null;
        }
    }

    private static string? FindRecentJvmErrorLogPath(string? instancePath, DateTime sessionStartUtc)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instancePath) || !Directory.Exists(instancePath))
                return null;

            var thresholdUtc = sessionStartUtc.AddSeconds(-5);
            return Directory.EnumerateFiles(instancePath, "hs_err_pid*.log", SearchOption.TopDirectoryOnly)
                .Select(p => new FileInfo(p))
                .Where(fi => fi.LastWriteTimeUtc >= thresholdUtc)
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .Select(fi => fi.FullName)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }
}
