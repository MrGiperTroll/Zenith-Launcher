using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CmlLib.Core;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.Version;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.Services;

public partial class LaunchService : ILaunchService, IGameOutputSource
{
    private readonly IInstanceService _instanceService;
    internal Func<string, string, CancellationToken, Task<bool>>? ConfirmOptiFineArtifact { get; set; }
    private sealed record RunningGame(Process Process, TaskCompletionSource Exit)
    {
        internal bool UserStopped { get; set; }
        internal string SessionId { get; } = Guid.NewGuid().ToString("N");
        internal Queue<string> Tail { get; } = new(120);
    }

    public event Action<InstanceModel, string>? SessionStarted;
    public event Action<PluginApi.PluginLogEntry>? GameLog;
    public event Action<InstanceModel, string, int, string[], bool>? SessionEnded;

    private void EmitLauncherLine(string message)
    {
        GameLog?.Invoke(new("", "", DateTimeOffset.UtcNow, "launcher", message));
        LogReceived?.Invoke(message);
    }
    private readonly Dictionary<string, RunningGame> _runningProcesses = new();
    private readonly object _processGate = new();

    internal Task? GetExitTask(Process process)
    {
        lock (_processGate)
            foreach (var game in _runningProcesses.Values)
                if (ReferenceEquals(game.Process, process)) return game.Exit.Task;
        return null;
    }
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InstallLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex SensitiveCommandLineArgRegex = new(
        @"(--(?:accessToken|session|clientId|xuid)(?:=|\s+))(?:""[^""]*""|'[^']*'|\S+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly SocketsHttpHandler HttpHandler = NetworkUrlSafety.CreateSafeSocketsHttpHandler(
        allowLoopbackProvider: () => false,
        pooledConnectionLifetime: TimeSpan.FromMinutes(2));

    internal static readonly HttpClient SharedHttp = new(HttpHandler)
    {
        Timeout = TimeSpan.FromSeconds(120),
    };

    static LaunchService()
    {
        SharedHttp.DefaultRequestHeaders.UserAgent.ParseAdd("ZenithLauncher");
        SharedHttp.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
    }

    internal static async Task<string> GetStringSafeAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!NetworkUrlSafety.IsSafePublicHttpsUrl(url, out var uri, allowLoopback: false) || uri == null)
            throw new InvalidOperationException($"Blocked unsafe URL: '{url}'.");

        using var deadline = BoundedHttpText.CreateDeadline(SharedHttp, cancellationToken);
        using var response = await NetworkUrlSafety.SendWithHttpsRedirectsAsync(
            SharedHttp,
            uri,
            allowLoopback: false,
            NetworkUrlSafety.DefaultMaxRedirects,
            HttpCompletionOption.ResponseHeadersRead,
            deadline.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(16 * 1024 * 1024, deadline.Token).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
    }

    // CmlLib rewrites <root>\version_manifest_v2.json on every InstallAsync /
    // GetAllVersionsAsync / GetVersionAsync call. When two flows run at once
    // they fight over that file; retry transient IOException conflicts.
    public static async Task<T> WithManifestRetryAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await action().ConfigureAwait(false);
            }
            // Only retry Windows sharing/lock violations. The downloader already retries broken streams.
            catch (IOException ex) when (attempt < 6 && ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static Task WithManifestRetryAsync(Func<Task> action, CancellationToken cancellationToken = default) =>
        WithManifestRetryAsync<object?>(async () => { await action().ConfigureAwait(false); return null; }, cancellationToken);

    private static LauncherConfigData GetConfig() => LauncherConfigData.Load();

    public event Action<int>? ProgressChanged;
    public event Action<string>? LogReceived;
    public event Action<string>? CurrentFileChanged;

    /// <summary>Raised on a background thread right after the game process started.</summary>
    public event Action<InstanceModel, string>? GameLaunched;

    /// <summary>Raised on a background thread when the game process exits (any exit code).</summary>
    public event Action<InstanceModel, int>? GameExited;

    private DateTime _lastProgressUpdate = DateTime.MinValue;

    public LaunchService(IInstanceService instanceService)
    {
        _instanceService = instanceService;
    }

    private void ThrottledProgress(int percent)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastProgressUpdate).TotalMilliseconds < 50) return;
        _lastProgressUpdate = now;
        ProgressChanged?.Invoke(percent);
    }

    private static string? TryGetFileProgressName(object e)
    {
        var t = e.GetType();
        foreach (var propName in new[] { "FileName", "Name" })
        {
            var p = t.GetProperty(propName);
            if (p == null || p.PropertyType != typeof(string)) continue;
            try
            {
                var v = p.GetValue(e) as string;
                if (!string.IsNullOrWhiteSpace(v)) return v;
            }
            catch { }
        }
        return null;
    }

    public void KillProcess(string instanceId)
    {
        lock (_processGate)
        {
            if (!_runningProcesses.TryGetValue(instanceId, out var game)) return;
            try
            {
                if (!game.Process.HasExited)
                {
                    game.Process.Kill(entireProcessTree: true);
                    game.UserStopped = true;
                }
                // The exit monitor still owns disposal; a retry may now reserve the ID.
                _runningProcesses.Remove(instanceId);
            }
            catch (Exception ex) { LauncherLog.Error($"Could not stop {instanceId}", ex); }
        }
    }

    public Task<bool> DownloadJavaRuntimeAsync(int major, string zenithRoot, bool forceRedownload = false, IProgress<double>? progress = null) =>
        JavaRuntimeService.DownloadJavaRuntimeAsync(major, zenithRoot, msg => EmitLauncherLine(msg), forceRedownload, progress);

    public Task<string?> ResolveJavaForDisplayAsync(string? instanceVersion) =>
        JavaRuntimeService.ResolveJavaForDisplayAsync(instanceVersion);

    public async Task<Process?> LaunchAsync(
        InstanceModel instance,
        AccountModel account,
        string? extraGameArgs = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? extraJvmArgs = null,
        IReadOnlyDictionary<string, string>? envVars = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var config = GetConfig();
        var zenithRoot = ZenithPaths.AppDataDir;
        ValidateSafeInstanceId(instance.Id);
        var instancesRoot = Path.GetFullPath(Path.Combine(zenithRoot, "instances"));
        string basePath = !string.IsNullOrWhiteSpace(instance.Path)
            ? instance.Path
            : EnsureChildPath(instancesRoot, instance.Id, "Instance path escapes instances directory.");

        IDisposable? usage = null;
        Process? process = null;
        bool ownershipTransferred = false;
        try
        {
            usage = _instanceService.BeginProfileUse(instance);
            EnsureInstanceDirectories(basePath);

            var logsDir = Path.GetFullPath(Path.Combine(zenithRoot, "logs"));
            Directory.CreateDirectory(logsDir);
            var logFilePath = EnsureChildPath(logsDir, $"instance_{instance.Id}.log", "Instance log path escapes logs directory.");
            LaunchLogWriter.SafeWrite(logFilePath, $"--- Launching {instance.Name} ({instance.LoaderType} {instance.Version}) ---\n");

            var mcPath = new MinecraftPath(zenithRoot) { BasePath = basePath };
            var launcher = CreateTrackedLauncher(mcPath);

            EmitLauncherLine($"Preparing {instance.Name} ({instance.LoaderType} {instance.Version})...");

            var (targetVersion, version) = await InstallVersionAndLoaderAsync(
                instance, config, zenithRoot, launcher, logFilePath, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            var nativesDir = Path.Combine(basePath, "natives");
            Directory.CreateDirectory(nativesDir);

            var launchOption = new MLaunchOption
            {
                Path = mcPath,
                StartVersion = version,
                Session = CreateSession(account),
                MaximumRamMb = instance.RamMb ?? ResolveDefaultRamMb(config, instance.Version),
                ScreenWidth = instance.GameWidth ?? (config?.GameWidth > 0 ? config.GameWidth : 1280),
                ScreenHeight = instance.GameHeight ?? (config?.GameHeight > 0 ? config.GameHeight : 720),
                FullScreen = instance.IsFullscreen ?? (config?.IsFullscreen ?? false),
                NativesDirectory = nativesDir
            };

            var jvmArgs = BuildConfiguredJvmArgs(instance, account, config, extraJvmArgs);

            if (account.Type == AccountType.ElyBy)
            {
                await PrepareElyByAuthlibAsync(zenithRoot, jvmArgs, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            var requiredJava = ResolveRequiredJavaMajor(instance, version);
            launchOption.JavaPath = await JavaRuntimeService.ResolveLaunchJavaAsync(
                instance, config, requiredJava, zenithRoot, msg => EmitLauncherLine(msg), cancellationToken).ConfigureAwait(false);

            if (Preparation.Current?.Offline == true)
            {
                if (!await JavaRuntimeService.CheckJavaVersionAsync(launchOption.JavaPath, requiredJava, cancellationToken).ConfigureAwait(false))
                    throw new InvalidDataException($"Java {requiredJava} ({launchOption.JavaPath})");
                ModRepair.CheckLocal(basePath, cancellationToken);
            }
            var actualJavaMajor = JavaVersionHelper.GetJavaMajor(launchOption.JavaPath);
            var targetJavaMajor = actualJavaMajor > 0 ? actualJavaMajor : requiredJava;

            ApplyJava4ShellMitigationIfNeeded(launchOption.JavaPath, jvmArgs);

            var safeArgs = GetSafeJvmArgs(targetJavaMajor);
            launchOption.JvmArgumentOverrides = BuildFinalJvmArgumentOverrides(version, jvmArgs, safeArgs, targetJavaMajor);

            cancellationToken.ThrowIfCancellationRequested();

            if (!NativesExtractor.EnsureNativesExtracted(version, zenithRoot, nativesDir, targetVersion, instance.Version, EmitLauncherLine)) throw new InvalidDataException("Native libraries could not be verified.");

            cancellationToken.ThrowIfCancellationRequested();
            process = launcher.BuildProcess(version, launchOption);

            process.StartInfo.Arguments = await LegacyAuthlibCompatibility.PrepareAsync(
                process.StartInfo.Arguments, mcPath.Library, instance.Version, account.Type, cancellationToken)
                .ConfigureAwait(false);
            ApplyPluginOverrides(process, extraGameArgs, envVars);
            LogCommandLine(process, logFilePath);

            ownershipTransferred = true;
            return StartMonitoredGameProcess(instance, account, process, logFilePath, cancellationToken, usage);
        }
        catch
        {
            if (!ownershipTransferred)
            {
                process?.Dispose();
                usage?.Dispose();
            }
            throw;
        }
    }

    internal async Task<(int Fixed, int Skipped)> PrepareOnlyAsync(InstanceModel instance, CancellationToken ct, AccountType? accountType = null)
    {
        ValidateSafeInstanceId(instance.Id);
        using var usage = _instanceService.BeginProfileUse(instance);
        var root = ZenithPaths.AppDataDir;
        var config = GetConfig();
        var launcher = CreateTrackedLauncher(new MinecraftPath(root) { BasePath = instance.Path });
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        var (targetVersion, version) = await InstallVersionAndLoaderAsync(instance, config, root, launcher,
            Path.Combine(logs, $"prepare_{instance.Id}.log"), ct).ConfigureAwait(false);
        var major = ResolveRequiredJavaMajor(instance, version);
        if (!NativesExtractor.EnsureNativesExtracted(version, root, Path.Combine(instance.Path, "natives"), targetVersion, instance.Version, EmitLauncherLine)) throw new InvalidDataException("Native libraries could not be verified.");
        var java = await JavaRuntimeService.ResolveLaunchJavaAsync(instance, config, major, root, EmitLauncherLine, ct).ConfigureAwait(false);
        if (!await JavaRuntimeService.CheckJavaVersionAsync(java, major, ct).ConfigureAwait(false))
            throw new InvalidDataException($"Java {major} ({java})");
        if (Preparation.Current?.Offline == true)
        {
            await CheckOfflineAccountAsync(accountType, root, ct).ConfigureAwait(false);
            ModRepair.CheckLocal(instance.Path, ct);
            return (0, 0);
        }
        return await ModRepair.CheckAsync(instance.Path, config?.CurseForgeApiKey, ct).ConfigureAwait(false);
    }

    internal static Task CheckOfflineAccountAsync(AccountType? accountType, string root, CancellationToken ct) =>
        accountType == AccountType.ElyBy ? PrepareElyByAuthlibAsync(root, [], ct) : Task.CompletedTask;

    private MinecraftLauncher CreateTrackedLauncher(MinecraftPath mcPath)
    {
        var launcher = MinecraftGameInstaller.CreateLauncher(mcPath);
        launcher.FileProgressChanged += (_, e) =>
        {
            if (e.TotalTasks > 0)
                ThrottledProgress((int)((double)e.ProgressedTasks / e.TotalTasks * 100));

            var file = TryGetFileProgressName(e);
            if (file != null)
                CurrentFileChanged?.Invoke(file);
        };
        launcher.ByteProgressChanged += (_, e) =>
        {
            if (e.TotalBytes > 0)
                ThrottledProgress((int)((double)e.ProgressedBytes / e.TotalBytes * 100));
        };
        return launcher;
    }

    internal static void ValidateSafeInstanceId(string? instanceId)
    {
        if (!WindowsPathSafety.IsValidInstanceId(instanceId))
            throw new InvalidDataException("Invalid instance ID.");
    }

    private static string EnsureChildPath(string parentDir, string fileName, string errorMessage)
    {
        var parentWithSep = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parentDir)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(parentWithSep, fileName));
        if (!full.StartsWith(parentWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(errorMessage);
        return full;
    }

    private static void EnsureInstanceDirectories(string basePath)
    {
        Directory.CreateDirectory(basePath);
        Directory.CreateDirectory(Path.Combine(basePath, "mods"));
        Directory.CreateDirectory(Path.Combine(basePath, "config"));
        Directory.CreateDirectory(Path.Combine(basePath, "shaderpacks"));
        Directory.CreateDirectory(Path.Combine(basePath, "resourcepacks"));
        Directory.CreateDirectory(Path.Combine(basePath, "saves"));
    }

    private async Task<(string TargetVersion, IVersion Version)> InstallVersionAndLoaderAsync(
        InstanceModel instance,
        LauncherConfigData? config,
        string zenithRoot,
        MinecraftLauncher launcher,
        string logFilePath,
        CancellationToken cancellationToken)
    {
        if (Preparation.Current?.Offline == true)
        {
            var local = Preparation.LocalTarget(instance);
            foreach (var id in new[] { instance.Version, local })
            {
                var path = Path.Combine(zenithRoot, "versions", id, id + ".json");
                if (!File.Exists(path)) throw new FileNotFoundException(id + ".json");
            }
            if (local != instance.Version)
                await launcher.InstallAsync(instance.Version, cancellationToken).ConfigureAwait(false);
            await launcher.InstallAsync(local, cancellationToken).ConfigureAwait(false);
            return (local, await launcher.GetVersionAsync(local, cancellationToken).ConfigureAwait(false));
        }

        // Serialize base vanilla install per version and loader install per (version, loaderType)
        // case-insensitively so parallel launches do not collide on shared files.
        var vanillaLock = InstallLocks.GetOrAdd($"vanilla:{instance.Version}", static _ => new SemaphoreSlim(1, 1));
        try
        {
            await vanillaLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await WithManifestRetryAsync(() => launcher.InstallAsync(instance.Version, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                vanillaLock.Release();
            }

            var targetVersion = instance.Version;
            cancellationToken.ThrowIfCancellationRequested();

            if (!instance.LoaderType.Equals("Vanilla", StringComparison.OrdinalIgnoreCase))
            {
                var loaderLock = InstallLocks.GetOrAdd($"loader:{instance.Version}:{instance.LoaderType}", static _ => new SemaphoreSlim(1, 1));
                await loaderLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    Action<string> log = msg => EmitLauncherLine(msg);
                    cancellationToken.ThrowIfCancellationRequested();

                    if (instance.LoaderType.Equals("Fabric", StringComparison.OrdinalIgnoreCase))
                    {
                        targetVersion = await ModLoaderInstaller.InstallFabricAsync(instance, zenithRoot, log, cancellationToken).ConfigureAwait(false);
                    }
                    else if (instance.LoaderType.Equals("Quilt", StringComparison.OrdinalIgnoreCase))
                    {
                        targetVersion = await ModLoaderInstaller.InstallQuiltAsync(instance, zenithRoot, log, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        var vanillaVersion = await WithManifestRetryAsync(
                            () => launcher.GetVersionAsync(instance.Version, cancellationToken).AsTask(),
                            cancellationToken).ConfigureAwait(false);
                        var reqJavaForInstaller = ResolveRequiredJavaMajor(instance, vanillaVersion);
                        var javaExeToUse = await ResolveInstallerJavaExecutableAsync(
                            instance, config, reqJavaForInstaller, zenithRoot, log, cancellationToken).ConfigureAwait(false);

                        cancellationToken.ThrowIfCancellationRequested();
                        if (instance.LoaderType.Equals("Forge", StringComparison.OrdinalIgnoreCase))
                        {
                            targetVersion = await ModLoaderInstaller.InstallForgeAsync(instance, zenithRoot, javaExeToUse, log, cancellationToken).ConfigureAwait(false);
                        }
                        else if (instance.LoaderType.Equals("NeoForge", StringComparison.OrdinalIgnoreCase))
                        {
                            targetVersion = await ModLoaderInstaller.InstallNeoForgeAsync(instance, zenithRoot, javaExeToUse, log, cancellationToken).ConfigureAwait(false);
                        }
                        else if (instance.LoaderType.Equals("OptiFine", StringComparison.OrdinalIgnoreCase))
                        {
                            targetVersion = await ModLoaderInstaller.InstallOptiFineAsync(instance, zenithRoot, javaExeToUse, log, cancellationToken, ConfirmOptiFineArtifact).ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    loaderLock.Release();
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await WithManifestRetryAsync(() => launcher.GetAllVersionsAsync(cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
            var version = await WithManifestRetryAsync(() => launcher.GetVersionAsync(targetVersion, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
            Preparation.Remember(instance, targetVersion);
            return (targetVersion, version);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException && !cancellationToken.IsCancellationRequested &&
            Preparation.Current?.UseRecordedInstallation(instance) == true)
        {
            var local = CreateTrackedLauncher(new MinecraftPath(zenithRoot) { BasePath = instance.Path });
            return await InstallVersionAndLoaderAsync(instance, config, zenithRoot, local, logFilePath, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            EmitLauncherLine("Launch cancelled.");
            LaunchLogWriter.SafeAppend(logFilePath, "[INFO] Launch cancelled by user.\n");
            LaunchLogWriter.FlushQueue(logFilePath);
            throw;
        }
        catch (Exception ex)
        {
            EmitLauncherLine($"[FATAL] Loader installation failed: {ex.Message}");
            EmitLauncherLine($"[FATAL] Stack trace: {ex}");
            LaunchLogWriter.SafeAppend(logFilePath, $"[FATAL] Loader installation failed: {ex}\n");
            throw;
        }
    }

    internal static async Task<string> ResolveInstallerJavaExecutableAsync(
        InstanceModel instance,
        LauncherConfigData? config,
        int reqJavaForInstaller,
        string zenithRoot,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var resolvedInstallerJava = await JavaRuntimeService.ResolveInstallerJavaAsync(
            instance, config, reqJavaForInstaller, zenithRoot, log, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(resolvedInstallerJava))
        {
            resolvedInstallerJava = await JavaRuntimeService.TryFindSystemJavaExecutableAsync(
                reqJavaForInstaller, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(resolvedInstallerJava))
        {
            log?.Invoke($"[ERROR] Java {reqJavaForInstaller} not found on PATH or runtime. Cannot install mod loader.");
            throw new InvalidOperationException($"Java {reqJavaForInstaller} is required but was not found on PATH or runtime.");
        }

        var dirName = Path.GetDirectoryName(resolvedInstallerJava);
        var consoleExe = !string.IsNullOrEmpty(dirName) ? Path.Combine(dirName, "java.exe") : null;
        return !string.IsNullOrEmpty(consoleExe) && File.Exists(consoleExe) ? consoleExe : resolvedInstallerJava;
    }

    private void LogCommandLine(Process process, string logFilePath)
    {
        var fullCommandLine = $"\"{process.StartInfo.FileName}\" {process.StartInfo.Arguments}";
        var safeCommandLine = SensitiveCommandLineArgRegex.Replace(fullCommandLine, "$1[REDACTED]");
        EmitLauncherLine("[DEBUG] Full command line:");
        EmitLauncherLine($"[DEBUG] {safeCommandLine}");
        LaunchLogWriter.SafeAppend(logFilePath, $"[DEBUG] Full command line:\n[DEBUG] {safeCommandLine}\n");
    }

    internal Process StartMonitoredGameProcess(
        InstanceModel instance,
        AccountModel account,
        Process process,
        string logFilePath,
        CancellationToken cancellationToken,
        IDisposable? existingUsage = null)
    {
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;

        var game = new RunningGame(process, new(TaskCreationOptions.RunContinuationsAsynchronously));
        void Receive(string stream, string? message)
        {
            if (message == null) return;
            try
            {
                var line = stream == "stderr" ? "[STDERR] " + message : message;
                lock (game.Tail)
                {
                    if (game.Tail.Count == 120) game.Tail.Dequeue();
                    game.Tail.Enqueue(line);
                    LaunchLogWriter.SafeAppend(logFilePath, line + "\n");
                    GameLog?.Invoke(new(game.SessionId, instance.Id, DateTimeOffset.UtcNow, stream, message));
                }
                LogReceived?.Invoke(message);
            }
            catch (Exception ex) { LauncherLog.Error("Game output listener failed", ex); }
        }
        process.OutputDataReceived += (_, e) => Receive("stdout", e.Data);
        process.ErrorDataReceived += (_, e) => Receive("stderr", e.Data);

        var startedAt = DateTime.UtcNow;
        IDisposable? usage = existingUsage;
        try
        {
            usage ??= _instanceService.BeginProfileUse(instance);
            lock (_processGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_runningProcesses.ContainsKey(instance.Id) || !process.Start())
                    throw new InvalidOperationException(string.Format(L10n.T("mw_status_launch_failed"), instance.Name));
                _runningProcesses.Add(instance.Id, game);
            }
        }
        catch { usage?.Dispose(); process.Dispose(); throw; }

        try
        {
            SessionStarted?.Invoke(instance, game.SessionId);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Dispatcher.UIThread.Post(() =>
            {
                instance.HasLaunchedInCurrentSession = true;
                instance.LastPlayed = startedAt;
                lock (_processGate)
                    if (_runningProcesses.GetValueOrDefault(instance.Id) == game) instance.IsRunning = true;
                _ = SaveInstanceSafeAsync(instance);
            });
            GameLaunched?.Invoke(instance, account.Type.ToString());
            return process;
        }
        catch
        {
            lock (_processGate)
                if (_runningProcesses.GetValueOrDefault(instance.Id) == game) KillProcess(instance.Id);
            throw;
        }
        finally
        {
            // Observe only after registration and launch notifications, even on partial startup.
            _ = ObserveExitAsync(game, instance, startedAt, logFilePath, usage);
        }
    }

    private async Task SaveInstanceSafeAsync(InstanceModel instance)
    {
        try
        {
            await _instanceService.SaveInstanceAsync(instance).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to save instance metadata for '{instance.Name}'", ex);
        }
    }

    private async Task ObserveExitAsync(RunningGame game, InstanceModel instance, DateTime start, string logFilePath, IDisposable usage)
    {
        var process = game.Process;
        // WaitForExitAsync enables Exited, rechecks HasExited after subscribing and drains both redirected streams.
        try { await process.WaitForExitAsync().ConfigureAwait(false); }
        catch (Exception ex)
        {
            LauncherLog.Error("Asynchronous process wait failed; falling back to a worker wait", ex);
            await Task.Run(process.WaitForExit).ConfigureAwait(false);
        }
        try
        {
            lock (_processGate)
            {
                if (_runningProcesses.GetValueOrDefault(instance.Id) == game)
                    _runningProcesses.Remove(instance.Id);
            }
            int code = process.ExitCode;
            var seconds = (long)(DateTime.UtcNow - start).TotalSeconds;
            Dispatcher.UIThread.Post(() =>
            {
                lock (_processGate)
                    if (!_runningProcesses.ContainsKey(instance.Id)) instance.IsRunning = false;
                if (seconds > 0)
                {
                    instance.PlaytimeSeconds += seconds;
                    _ = SaveInstanceSafeAsync(instance);
                }
            });
            LaunchLogWriter.SafeAppend(logFilePath, $"[DEBUG] Process exited with code {code}\n");
            LaunchLogWriter.FlushQueue(logFilePath);
            SessionEnded?.Invoke(instance, game.SessionId, code, game.Tail.ToArray(), game.UserStopped);
            GameExited?.Invoke(instance, code);
            EmitLauncherLine($"Game {instance.Name} exited with code {code}.");
        }
        catch (Exception ex) { LauncherLog.Error("Game exit notification failed", ex); }
        finally
        {
            usage.Dispose();
            process.Dispose();
            game.Exit.TrySetResult();
        }
    }
}
