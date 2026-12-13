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
        "-xbootclasspath"
    ];

    private static readonly string[] SensitiveEnvVars =
    [
        "JAVA_TOOL_OPTIONS",
        "_JAVA_OPTIONS",
        "JDK_JAVA_OPTIONS",
        "LD_PRELOAD",
        "DYLD_INSERT_LIBRARIES"
    ];

    public async Task<BeforeLaunchResult> InvokeBeforeGameLaunchAsync(InstanceModel instance, CancellationToken ct = default)
    {
        var active = SnapshotActiveInstances();
        if (active.Count == 0)
            return BeforeLaunchResult.AllowedEmpty;

        var combinedArgs = new List<string>();
        var combinedEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var combinedGameArgs = new List<string>();
        bool cancelled = false;
        string? cancelReason = null;
        var instanceInfo = PluginInstanceMapper.FromModel(instance);

        foreach (var plugin in active)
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
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
                continue;
            }

            var hasJvmAdvanced = plugin.Manifest.RuntimeKind == PluginRuntimeKind.ManagedDll ||
                                 IsPermissionGranted(plugin.Manifest.Id, PluginPermissions.JvmAdvanced);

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
                        RecordAudit(plugin.Manifest.Id, "jvm.advanced", $"Added '{trimmed}'", PluginAuditOutcome.Allowed);
                    }
                    else
                    {
                        RecordAudit(
                            plugin.Manifest.Id,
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
                        RecordAudit(plugin.Manifest.Id, "env.advanced", $"Set '{trimmedKey}'", PluginAuditOutcome.Allowed);
                    }
                    else
                    {
                        RecordAudit(
                            plugin.Manifest.Id,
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

            foreach (var rawGameArg in perPluginCtx.GameArgs)
            {
                if (!string.IsNullOrWhiteSpace(rawGameArg))
                    combinedGameArgs.Add(rawGameArg.Trim());
            }

            if (perPluginCtx.Cancel)
            {
                cancelled = true;
                cancelReason = perPluginCtx.CancelReason;
                RecordAudit(
                    plugin.Manifest.Id,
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

        var lower = arg.Trim().ToLowerInvariant();
        if (MatchesAdvancedPrefix(lower))
            return true;

        var parts = lower.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (MatchesAdvancedPrefix(part))
                return true;
        }

        return false;
    }

    private static bool MatchesAdvancedPrefix(string tokenLower)
    {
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

    internal Task InvokeGameExitedAsync(InstanceModel instance, int exitCode, string sessionId, string[]? tail)
    {
        var hadLaunchTimestamp = _launchTimestamps.TryRemove(sessionId.Length == 0 ? instance.Id : sessionId, out var sessionStartUtc);
        var effectiveStartUtc = hadLaunchTimestamp ? sessionStartUtc : DateTime.UtcNow.AddMinutes(-5);
        var scanSessionArtifacts = exitCode != 0 || hadLaunchTimestamp;

        if (SnapshotActiveInstances().Count == 0)
            return Task.CompletedTask;

        var info = PluginInstanceMapper.FromModel(instance, sessionId);
        var exitInfo = new PluginGameExitInfo
        {
            Instance = info,
            ExitCode = exitCode,
            TailLogs = tail ?? ReadInstanceTailLogs(instance.Id, 120),
            CrashReportPath = scanSessionArtifacts ? FindRecentCrashReportPath(instance.Path, effectiveStartUtc) : null,
            LatestLogPath = ResolveLatestLogPath(instance.Path),
            JvmErrorLogPath = scanSessionArtifacts ? FindRecentJvmErrorLogPath(instance.Path, effectiveStartUtc) : null
        };

        return _delivery.Barrier(() => DispatchToActiveAsync(plugin => plugin.InvokeGameExitedAsync(exitInfo)));
    }

    public void InvokeLogReceived(string line) =>
        InvokeGameLog(new PluginLogEntry("", "", DateTimeOffset.UtcNow, "launcher", line));

    public void InvokeGameLog(PluginLogEntry entry) => _delivery.Post(entry);

    private void DeliverLog(PluginLogEntry entry)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            if (_loadedInstances.Count == 0)
                return;
            active = _loadedInstances.Values.Where(p => p.SubscribesToLogReceived).ToList();
        }

        foreach (var plugin in active)
        {
            try
            {
                plugin.InvokeGameLog(entry);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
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

    private List<IPluginInstance> SnapshotActiveInstances()
    {
        lock (_stateLock)
        {
            return _loadedInstances.Values.ToList();
        }
    }

    private async Task DispatchToActiveAsync(Func<IPluginInstance, Task> invoke)
    {
        var active = SnapshotActiveInstances();
        if (active.Count == 0)
            return;

        foreach (var plugin in active)
        {
            try
            {
                await invoke(plugin);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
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

    private static string? ResolveLatestLogPath(string? instancePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instancePath))
                return null;

            var latestPath = Path.Combine(instancePath, "logs", "latest.log");
            return File.Exists(latestPath) ? Path.GetFullPath(latestPath) : null;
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
