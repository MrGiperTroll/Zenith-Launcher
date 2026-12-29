using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Launch;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels.Components;

public partial class LaunchViewModel : ViewModelBase
{
    private readonly ILaunchService _launchService;
    private readonly IAccountService _accountService;
    private readonly IInstanceService _instanceService;
    private readonly ConsoleViewModel _console;
    // Each operation disposes only its own CTS. Removing a cancelled owner allows immediate retry.
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _launchCtsMap = new();

    public Func<InstanceModel?>? GetSelectedInstance { get; set; }
    public Func<AccountModel?>? GetSelectedAccount { get; set; }
    public Func<string>? GetActiveAccountName { get; set; }
    public Func<string>? GetSelectedJavaMode { get; set; }
    public Action<string>? SetSelectedJavaMode { get; set; }
    public Action<bool>? SetElyByErrorOpen { get; set; }
    public Action? OpenAccountsRequested { get; set; }
    public Func<bool>? IsStartupRefreshCompleted { get; set; }
    public Action? WakeStartupRefreshRequested { get; set; }
    public Action<string>? OnStatusChanged { get; set; }
    public Action? SaveLauncherConfigRequested { get; set; }
    public Action? FlushConfigRequested { get; set; }
    public Action? RefreshStateRequested { get; set; }
    public Action<int, string>? OnJavaLocationDetected { get; set; }
    public Action? OnLauncherSettingsUpdateJavaDisplayRequested { get; set; }
    public Action<InstanceModel>? SelectInstanceRequested { get; set; }
    public Func<IEnumerable<InstanceModel>>? GetInstances { get; set; }
    public Func<InstanceModel, CancellationToken, Task<Services.Plugins.BeforeLaunchResult>>? BeforeGameLaunchHook { get; set; }

    [ObservableProperty]
    private bool _isLaunching;

    partial void OnIsLaunchingChanged(bool value)
    {
        OnPropertyChanged(nameof(LaunchButtonText));
        OnPropertyChanged(nameof(CanLaunchOrCancel));
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(IsLaunchProgressIndeterminate));
    }

    [ObservableProperty]
    private double _launchProgress;

    partial void OnLaunchProgressChanged(double value)
    {
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(IsLaunchProgressIndeterminate));
    }

    [ObservableProperty]
    private string _statusText = string.Empty;

    partial void OnStatusTextChanged(string value)
    {
        OnStatusChanged?.Invoke(value);
    }

    [ObservableProperty]
    private string _currentDownloadFile = string.Empty;

    public bool IsDownloading => IsLaunching && LaunchProgress < 100;
    public bool IsLaunchProgressIndeterminate => IsLaunching && LaunchProgress <= 0.5;

    public bool CanLaunch
    {
        get
        {
            var inst = GetSelectedInstance?.Invoke();
            return inst == null || (!inst.IsRunning && !_launchCtsMap.ContainsKey(inst.Id));
        }
    }

    public bool CanLaunchOrCancel => CanLaunch || IsLaunching;

    public string LaunchButtonText
    {
        get
        {
            if (IsLaunching) return L10n.T("cancel");
            var inst = GetSelectedInstance?.Invoke();
            if (inst?.IsRunning == true) return L10n.T("status_running");
            return L10n.T(HasContinuation ? "pack_manual_continue" : "btn_launch_game");
        }
    }

    [ObservableProperty] private string _customJavaPath = string.Empty;
    [ObservableProperty] private string _currentJavaDisplay = "";
    [ObservableProperty] private string _resolvedJavaPath = "";
    [ObservableProperty] private bool _isCustomJavaMode;
    [ObservableProperty] private string _jvmArgs = "-XX:+UseG1GC -XX:+ParallelRefProcEnabled -XX:MaxGCPauseMillis=200 -XX:+UnlockExperimentalVMOptions -XX:+DisableExplicitGC";

    [ObservableProperty] private int _minRamMb = 512;
    partial void OnMinRamMbChanged(int value)
    {
        if (value > RamMb)
            RamMb = value;
        SaveLauncherConfigRequested?.Invoke();
    }

    [ObservableProperty] private int _ramMb = 4096;
    partial void OnRamMbChanged(int value)
    {
        if (value < MinRamMb)
            MinRamMb = value;
        SaveLauncherConfigRequested?.Invoke();
    }

    [ObservableProperty] private int _maxRamMb = 16384;

    [RelayCommand]
    public void StepMinRamDown() => MinRamMb = Math.Clamp(MinRamMb - 512, 512, MaxRamMb);

    [RelayCommand]
    public void StepMinRamUp() => MinRamMb = Math.Clamp(MinRamMb + 512, 512, MaxRamMb);

    [RelayCommand]
    public void StepRamDown() => RamMb = Math.Clamp(RamMb - 512, 512, MaxRamMb);

    [RelayCommand]
    public void StepRamUp() => RamMb = Math.Clamp(RamMb + 512, 512, MaxRamMb);

    [ObservableProperty] private string _selectedLaunchBehavior = "KeepOpen";
    public ObservableCollection<string> LaunchBehaviors { get; } = new() { "KeepOpen", "Hide", "Close" };
    partial void OnSelectedLaunchBehaviorChanged(string value) => SaveLauncherConfigRequested?.Invoke();

    private bool _updatingResolution;

    [ObservableProperty] private int _gameWidth = 1280;
    partial void OnGameWidthChanged(int value)
    {
        if (_updatingResolution) return;
        _updatingResolution = true;
        try
        {
            var clamped = Math.Clamp(value, 800, 7680);
            if (clamped != value)
            {
                GameWidth = clamped;
                value = clamped;
            }
            if (IsLockAspectRatio && value > 0)
                GameHeight = Math.Clamp(value * 9 / 16, 600, 4320);
        }
        finally
        {
            _updatingResolution = false;
        }
    }

    [ObservableProperty] private int _gameHeight = 720;
    partial void OnGameHeightChanged(int value)
    {
        if (_updatingResolution) return;
        _updatingResolution = true;
        try
        {
            var clamped = Math.Clamp(value, 600, 4320);
            if (clamped != value)
            {
                GameHeight = clamped;
                value = clamped;
            }
            if (IsLockAspectRatio && value > 0)
                GameWidth = Math.Clamp(value * 16 / 9, 800, 7680);
        }
        finally
        {
            _updatingResolution = false;
        }
    }

    [ObservableProperty] private bool _isFullscreen = false;
    [ObservableProperty] private bool _isLockAspectRatio = false;

    [ObservableProperty] private bool _optiFineMirrorWarningAccepted;
    [ObservableProperty] private bool _isOptiFineConfirmOpen;
    private TaskCompletionSource<bool>? _optiFineConfirmTcs;
    internal Func<InstanceModel, CancellationToken, Task<bool>>? ConfirmOptiFineMirrorOverride { get; set; }

    [RelayCommand]
    public void ConfirmOptiFineMirror()
    {
        OptiFineMirrorWarningAccepted = true;
        IsOptiFineConfirmOpen = false;
        SaveLauncherConfigRequested?.Invoke();
        FlushConfigRequested?.Invoke();
        _optiFineConfirmTcs?.TrySetResult(true);
    }

    [RelayCommand]
    public void CancelOptiFineMirror()
    {
        IsOptiFineConfirmOpen = false;
        _optiFineConfirmTcs?.TrySetResult(false);
    }

    private static bool IsOptiFineAlreadyInstalled(InstanceModel instance)
    {
        var versionsDir = Path.Combine(ZenithPaths.AppDataDir, "versions");
        if (!Directory.Exists(versionsDir) || string.IsNullOrWhiteSpace(instance.Version))
            return false;

        var prefix = $"{instance.Version}-OptiFine_";
        if (!string.IsNullOrWhiteSpace(instance.LoaderVersion) &&
            !string.Equals(instance.LoaderVersion, "Latest (Auto)", StringComparison.OrdinalIgnoreCase))
        {
            var exactId = $"{prefix}{instance.LoaderVersion}";
            return File.Exists(Path.Combine(versionsDir, exactId, $"{exactId}.json"));
        }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(versionsDir, $"{prefix}*"))
            {
                var id = Path.GetFileName(dir);
                if (File.Exists(Path.Combine(dir, $"{id}.json")))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"Failed checking installed OptiFine versions: {ex.Message}");
        }
        return false;
    }

    private async Task<bool> EnsureOptiFineMirrorAcceptedAsync(InstanceModel instance, CancellationToken ct)
    {
        if (!string.Equals(instance.LoaderType, "OptiFine", StringComparison.OrdinalIgnoreCase))
            return true;
        if (OptiFineMirrorWarningAccepted || IsOptiFineAlreadyInstalled(instance))
            return true;

        if (ConfirmOptiFineMirrorOverride != null)
        {
            var accepted = await ConfirmOptiFineMirrorOverride(instance, ct);
            if (accepted)
            {
                OptiFineMirrorWarningAccepted = true;
                SaveLauncherConfigRequested?.Invoke();
                FlushConfigRequested?.Invoke();
            }
            return accepted;
        }

        if (_optiFineConfirmTcs != null) return false;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _optiFineConfirmTcs = tcs;
        IsOptiFineConfirmOpen = true;
        try
        {
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            return await tcs.Task.ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_optiFineConfirmTcs, tcs))
                _optiFineConfirmTcs = null;
            IsOptiFineConfirmOpen = false;
        }
    }

    [ObservableProperty] private bool _isElyByErrorOpen = false;
    [ObservableProperty] private string _elyByErrorMessage = "A connection issue occurred while preparing the game. Please verify your internet connection.\n\nRecommendation: Try switching to an Offline account to launch and play without an internet connection.";

    [ObservableProperty] private string _javaDownloadStatus = string.Empty;
    [ObservableProperty] private int _isJavaDownloading;
    public bool CanDownloadJava => IsJavaDownloading == 0;
    partial void OnIsJavaDownloadingChanged(int value) => OnPropertyChanged(nameof(CanDownloadJava));

    [ObservableProperty] private bool _isJavaInstallerOpen;
    [ObservableProperty] private bool _isEffectiveJavaPathInvalid = false;
    [ObservableProperty] private string _effectiveJavaPath = "";

    partial void OnEffectiveJavaPathChanged(string value)
    {
        IsEffectiveJavaPathInvalid = !string.IsNullOrWhiteSpace(value) && value != "java" && !File.Exists(value);
        if (!string.Equals(value, ResolvedJavaPath, StringComparison.Ordinal) && !string.Equals(value, CustomJavaPath, StringComparison.Ordinal))
        {
            CustomJavaPath = value;
            ResolvedJavaPath = value;
            if (GetSelectedJavaMode?.Invoke() != "Custom")
                SetSelectedJavaMode?.Invoke("Custom");
            SaveLauncherConfigRequested?.Invoke();
        }
    }

    partial void OnCustomJavaPathChanged(string value) => UpdateJavaDisplay();

    private void OnProgress(int value)
    {
        if (Services.Plugins.PluginServiceRegistry.Original(_launchService) is not LaunchService)
            Dispatcher.UIThread.Post(() => LaunchProgress = value);
    }
    private void OnCurrentFile(string file)
    {
        if (Services.Plugins.PluginServiceRegistry.Original(_launchService) is not LaunchService)
            Dispatcher.UIThread.Post(() => CurrentDownloadFile = file);
    }

    internal void DetachServiceEvents()
    {
        _launchService.ProgressChanged -= OnProgress;
        _launchService.CurrentFileChanged -= OnCurrentFile;
        _launchService.LogReceived -= _console.AppendLog;
    }

    public LaunchViewModel(
        ILaunchService launchService,
        IAccountService accountService,
        IInstanceService instanceService,
        ConsoleViewModel console)
    {
        _launchService = launchService;
        _accountService = accountService;
        _instanceService = instanceService;
        _console = console;

        _launchService.ProgressChanged += OnProgress;
        _launchService.CurrentFileChanged += OnCurrentFile;
        _launchService.LogReceived += _console.AppendLog;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var memStatus = new MEMORYSTATUSEX();
                memStatus.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (GlobalMemoryStatusEx(ref memStatus))
                    MaxRamMb = (int)(memStatus.ullTotalPhys / (1024 * 1024));
            }
        }
        catch { MaxRamMb = 16384; }
    }

    public void NotifyInstanceChanged()
    {
        IsLaunching = (GetSelectedInstance?.Invoke() ?? _instanceService.GetSelectedInstance()) is { } current && IsInstanceLaunching(current.Id);
        RefreshTransfer();
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(CanLaunchOrCancel));
        OnPropertyChanged(nameof(LaunchButtonText));
    }

    public bool IsInstanceLaunching(string instanceId) => _launchCtsMap.ContainsKey(instanceId);

    public void StopInstance(InstanceModel? inst)
    {
        if (inst == null) return;
        if (_launchCtsMap.TryRemove(inst.Id, out var owner))
        {
            try { owner.Cancel(); }
            catch (ObjectDisposedException) { /* CTS disposed concurrently as launch exited. */ }
        }
        _launchService.KillProcess(inst.Id);
        _jobs.Remove(inst.Id);
        _names.Remove(inst.Id);
        _states.Remove(inst.Id);
        _resume.Remove(inst.Id);
        inst.IsLaunching = false;
        inst.IsRunning = false;
        NotifyInstanceChanged();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task LaunchOrCancelAsync()
    {
        var instance = GetSelectedInstance?.Invoke() ?? _instanceService.GetSelectedInstance();
        if (instance != null && IsInstanceLaunching(instance.Id))
        {
            StopInstance(instance);
            StatusText = L10n.T("mw_status_launch_cancelled");
            return;
        }
        if (instance != null && _resume.TryGetValue(instance.Id, out var pending))
        {
            if (pending == Work.Repair) await RepairAsync();
            else await LaunchGameWithArgsCoreAsync(null, pending == Work.Offline);
            return;
        }
        await LaunchGameAsync();
    }

    [RelayCommand]
    public async Task LaunchGameAsync() => await LaunchGameWithArgsAsync(null);

    public async Task LaunchGameWithArgsAsync(string? extraArgs) =>
        _ = await LaunchGameWithArgsCoreAsync(extraArgs);

    internal async Task<bool> LaunchGameWithArgsCoreAsync(string? extraArgs, bool offline = false)
    {
        var instance = GetSelectedInstance?.Invoke() ?? _instanceService.GetSelectedInstance();
        if (instance == null) return false;
        if (instance.IsRunning || _launchCtsMap.ContainsKey(instance.Id)) return false;

        var account = _accountService.GetActiveAccount();
        if (account == null)
        {
            StatusText = L10n.T("mw_status_account_required");
            OpenAccountsRequested?.Invoke();
            return false;
        }

        FlushConfigRequested?.Invoke();

        using var launchCts = new CancellationTokenSource();
        if (!_launchCtsMap.TryAdd(instance.Id, launchCts)) return false;
        var ct = launchCts.Token;
        var work = offline ? Work.Offline : Work.Play;
        _jobs[instance.Id] = work;
        _names[instance.Id] = instance.Name;
        _resume.Remove(instance.Id);
        _states.Remove(instance.Id);
        using var job = Track(instance.Id, launchCts, offline);
        try
        {
            using var usage = _instanceService.BeginProfileUse(instance);
            instance.IsLaunching = true;

            NotifyInstanceChanged();
            LaunchProgress = 0;
            StatusText = L10n.T("prep_checking");
            DiscordPresenceService.SetLaunchingGame(instance.Name);

            ct.ThrowIfCancellationRequested();
            if (Services.Plugins.PluginServiceRegistry.Original(_launchService) is LaunchService)
            {
                await job.DetectOfflineAsync(instance, ct);
                offline = job.Offline;
                if (offline) _jobs[instance.Id] = Work.Offline;
                RefreshTransfer();
            }
            var javaMode = instance.JavaMode;
            if (string.IsNullOrWhiteSpace(javaMode))
                javaMode = string.IsNullOrWhiteSpace(instance.CustomJavaPath) ? GetSelectedJavaMode?.Invoke() : "Custom";
            var customJava = string.IsNullOrWhiteSpace(instance.CustomJavaPath) ? CustomJavaPath : instance.CustomJavaPath;
            if (string.Equals(javaMode, "Custom", StringComparison.OrdinalIgnoreCase) && !File.Exists(customJava))
            {
                StatusText = L10n.T("mw_status_java_invalid");
                return false;
            }

            if (!offline && !await EnsureOptiFineMirrorAcceptedAsync(instance, ct))
            {
                StatusText = L10n.T("mw_status_launch_cancelled");
                return false;
            }

            IReadOnlyList<string>? pluginJvmArgs = null;
            IReadOnlyDictionary<string, string>? pluginEnvVars = null;
            var combinedGameArgs = extraArgs;

            if (!offline && (account.Type is AccountType.Microsoft or AccountType.ElyBy) &&
                !string.IsNullOrWhiteSpace(account.RefreshToken))
            {
                bool backgroundPending = IsStartupRefreshCompleted is { } check && !check();
                if (account.IsSessionExpiredOrExpiring() || backgroundPending)
                {
                    WakeStartupRefreshRequested?.Invoke();
                    var prevAccessToken = account.AccessToken;
                    var refreshedAccount = await _accountService.EnsureSessionFreshAsync(
                        account.Id, forceRefresh: backgroundPending, ct);
                    ct.ThrowIfCancellationRequested();
                    if (refreshedAccount == null)
                    {
                        StatusText = L10n.T("mw_status_account_required");
                        OpenAccountsRequested?.Invoke();
                        return false;
                    }
                    account = refreshedAccount;
                    if (!string.Equals(prevAccessToken, account.AccessToken, StringComparison.Ordinal))
                        RefreshStateRequested?.Invoke();
                }
            }

            if (BeforeGameLaunchHook != null)
            {
                var beforeLaunch = await BeforeGameLaunchHook(instance, ct);
                ct.ThrowIfCancellationRequested();
                if (beforeLaunch.Cancelled)
                {
                    StatusText = string.IsNullOrWhiteSpace(beforeLaunch.CancelReason)
                        ? L10n.T("plugins_launch_cancelled")
                        : string.Format(L10n.T("plugins_launch_cancelled_reason"), beforeLaunch.CancelReason);
                    LauncherLog.Info($"Launch of '{instance.Name}' cancelled by plugin: {beforeLaunch.CancelReason}");
                    return false;
                }

                if (beforeLaunch.ExtraJvmArgs.Count > 0)
                    pluginJvmArgs = beforeLaunch.ExtraJvmArgs;

                if (beforeLaunch.EnvVars.Count > 0)
                    pluginEnvVars = beforeLaunch.EnvVars;

                if (beforeLaunch.ExtraGameArgs.Count > 0)
                {
                    var appended = string.Join(' ', beforeLaunch.ExtraGameArgs.Where(a => !string.IsNullOrWhiteSpace(a)));
                    if (!string.IsNullOrWhiteSpace(appended))
                    {
                        combinedGameArgs = string.IsNullOrWhiteSpace(combinedGameArgs)
                            ? appended
                            : $"{combinedGameArgs} {appended}";
                    }
                }
            }

            ct.ThrowIfCancellationRequested();
            if (!offline) _resume[instance.Id] = work;
            var process = await Task.Run(() => _launchService.LaunchAsync(instance, account, combinedGameArgs, ct, pluginJvmArgs, pluginEnvVars), ct);
            ct.ThrowIfCancellationRequested();
            _resume.Remove(instance.Id);
            StatusText = string.Format(L10n.T("mw_status_launched"), instance.Name);
            ApplyLaunchBehavior(process);
            return true;
        }
        catch (Exception) when (ct.IsCancellationRequested) { return false; }
        catch (OperationCanceledException)
        {
            StatusText = L10n.T("mw_status_launch_cancelled");
            return false;
        }
        catch (Exception ex) when (offline)
        {
            LauncherLog.Error("Offline launch failed", ex);
            StatusText = string.Format(L10n.T("prep_unavailable"), ex.Message);
            _resume.Remove(instance.Id);
            return false;
        }
        catch (HttpRequestException ex)
        {
            var acc = GetSelectedAccount?.Invoke() ?? account;
            if (acc?.Type == Models.AccountType.ElyBy)
            {
                IsElyByErrorOpen = true;
                SetElyByErrorOpen?.Invoke(true);
                StatusText = L10n.T("mw_status_conn_error");
            }
            else
            {
                StatusText = string.Format(L10n.T("mw_status_http_error"), ex.Message);
            }
            return false;
        }
        catch (InvalidOperationException ex)
        {
            _console.AppendLog($"[ERROR] {ex.Message}");
            _console.AppendLog($"[ERROR] Stack: {ex}");
            StatusText = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Launch failed for {instance.Name}", ex);
            StatusText = string.Format(L10n.T("mw_status_launch_failed"), ex.Message);
            _console.AppendLog($"[CRITICAL ERROR] {ex}");
            return false;
        }
        finally
        {
            if (_launchCtsMap.TryRemove(new KeyValuePair<string, CancellationTokenSource>(instance.Id, launchCts)))
            {
                _jobs.Remove(instance.Id);
                _names.Remove(instance.Id);
                _states.Remove(instance.Id);
                instance.IsLaunching = false;
                NotifyInstanceChanged();
                if (!instance.IsRunning) DiscordPresenceService.SetBrowsingProfiles();
            }
        }
    }

    private void ApplyLaunchBehavior(Process? process)
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop || desktop.MainWindow == null)
            return;

        if (string.Equals(SelectedLaunchBehavior, "Hide", StringComparison.OrdinalIgnoreCase))
        {
            if (process != null && Services.Plugins.PluginServiceRegistry.Original(_launchService) is LaunchService service && service.GetExitTask(process) is { IsCompleted: false } exit)
                _ = HideUntilExitAsync(desktop, exit);
        }
        else if (string.Equals(SelectedLaunchBehavior, "Close", StringComparison.OrdinalIgnoreCase))
            Dispatcher.UIThread.Post(() => desktop.MainWindow?.Close());
    }

    private static async Task HideUntilExitAsync(IClassicDesktopStyleApplicationLifetime desktop, Task exit)
    {
        if (desktop.MainWindow is not { } window) return;
        window.WindowState = Avalonia.Controls.WindowState.Minimized;
        await exit;
        if (desktop.MainWindow != window || !window.IsVisible) return;
        window.WindowState = Avalonia.Controls.WindowState.Normal;
        window.Activate();
    }

    [RelayCommand]
    public async Task DownloadJavaAsync(object? parameter) => await DownloadJavaCoreAsync(parameter, force: false, progress: null);

    public async Task<bool> DownloadJavaCoreAsync(object? parameter, bool force = false, IProgress<double>? progress = null)
    {
        if (!int.TryParse(parameter?.ToString(), out var major)) return false;
        if (IsJavaDownloading != 0) return false;

        IsJavaDownloading = major;
        JavaDownloadStatus = string.Format(L10n.T("java_status_installing"), major);
        StatusText = JavaDownloadStatus;

        try
        {
            var ok = await Task.Run(() => _launchService.DownloadJavaRuntimeAsync(major, ZenithPaths.AppDataDir, forceRedownload: force, progress: progress));

            JavaDownloadStatus = ok
                ? string.Format(L10n.T("java_status_installed"), major)
                : string.Format(L10n.T("java_status_failed"), major);
            StatusText = JavaDownloadStatus;

            if (ok)
            {
                var detectedPath = await Task.Run(() => JavaRuntimeService.FindLocalJavaAsync(major, ZenithPaths.AppDataDir));
                if (!string.IsNullOrWhiteSpace(detectedPath)) OnJavaLocationDetected?.Invoke(major, detectedPath);
                SaveLauncherConfigRequested?.Invoke();
                OnLauncherSettingsUpdateJavaDisplayRequested?.Invoke();
            }
            return ok;
        }
        catch (Exception ex)
        {
            JavaDownloadStatus = string.Format(L10n.T("java_install_failed_msg"), major, ex.Message);
            StatusText = JavaDownloadStatus;
            return false;
        }
        finally
        {
            IsJavaDownloading = 0;
            UpdateJavaDisplay();
        }
    }

    public void UpdateJavaDisplay()
    {
        var mode = GetSelectedJavaMode?.Invoke() ?? "Recommended";
        IsCustomJavaMode = mode == "Custom";

        switch (mode)
        {
            case "Custom":
                CurrentJavaDisplay = JavaVersionHelper.CustomDisplay(CustomJavaPath);
                ResolvedJavaPath = CustomJavaPath;
                EffectiveJavaPath = CustomJavaPath;
                break;

            case "System":
                CurrentJavaDisplay = L10n.T("java_display_system_path");
                ResolvedJavaPath = JavaVersionHelper.FindSystemJavaPath() ?? "";
                EffectiveJavaPath = ResolvedJavaPath;
                break;

            default: // Recommended
                var inst = GetSelectedInstance?.Invoke() ?? _instanceService.GetSelectedInstance();
                CurrentJavaDisplay = inst != null
                    ? JavaVersionHelper.RecommendedDisplay(inst.Version)
                    : L10n.T("java_display_auto");
                ResolvedJavaPath = "";
                EffectiveJavaPath = "";
                _ = ResolveRecommendedJavaPathAsync(inst?.Version);
                break;
        }
    }

    public async Task ResolveRecommendedJavaPathAsync(string? mcVersion)
    {
        try
        {
            var path = await _launchService.ResolveJavaForDisplayAsync(mcVersion);
            if (GetSelectedInstance?.Invoke() is { } current && current.Version != mcVersion) return;
            if ((GetSelectedJavaMode?.Invoke() ?? "Recommended") != "Recommended") return;
            ResolvedJavaPath = path ?? "";
            EffectiveJavaPath = ResolvedJavaPath;
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to resolve the recommended Java path for display.", ex);
        }
    }

    public Task<string?> ResolveJavaForEditorAsync(string? instanceVersion) =>
        _launchService.ResolveJavaForDisplayAsync(instanceVersion);

    [RelayCommand]
    public async Task PickCustomJavaAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

        if (topLevel?.StorageProvider != null)
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L10n.T("dlg_select_java"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(L10n.T("ft_java_exe")) { Patterns = new[] { "javaw.exe", "java.exe", "java" } },
                    FilePickerFileTypes.All
                }
            });

            if (files.Count > 0)
            {
                var chosen = files[0].Path.LocalPath;
                CustomJavaPath = chosen;
                ResolvedJavaPath = chosen;
                EffectiveJavaPath = chosen;
                SetSelectedJavaMode?.Invoke("Custom");
                SaveLauncherConfigRequested?.Invoke();
            }
        }
    }

    [RelayCommand]
    public Task BrowseJavaPathAsync() => PickCustomJavaAsync();

    [RelayCommand]
    public void OpenJavaInstaller()
    {
        IsJavaInstallerOpen = true;
        DiscordPresenceService.SetChoosingVersion();
    }

    [RelayCommand]
    public void CloseJavaInstaller()
    {
        IsJavaInstallerOpen = false;
        DiscordPresenceService.SetBrowsingProfiles();
        UpdateJavaDisplay();
    }

    [RelayCommand]
    public async Task SwitchToOfflineAccountAsync()
    {
        IsElyByErrorOpen = false;
        try
        {
            var selectedAccount = GetSelectedAccount?.Invoke();
            var activeName = GetActiveAccountName?.Invoke() ?? "Steve";
            var targetName = !string.IsNullOrWhiteSpace(selectedAccount?.Username)
                ? selectedAccount.Username
                : (!string.IsNullOrWhiteSpace(activeName) ? activeName : "Steve");

            var existingAccounts = _accountService.GetAccounts();
            var offlineAcc = existingAccounts.FirstOrDefault(a => a.Type == AccountType.Offline && string.Equals(a.Username, targetName, StringComparison.OrdinalIgnoreCase));

            if (offlineAcc == null)
            {
                offlineAcc = await _accountService.AddOfflineAccountAsync(targetName);
            }

            _accountService.SetActiveAccount(offlineAcc.Id);
            RefreshStateRequested?.Invoke();
        }
        catch (Exception)
        {
            StatusText = L10n.T("mw_status_switch_failed");
        }
    }

    public bool HasProfile(string idOrName)
    {
        var instances = GetInstances?.Invoke() ?? _instanceService.GetInstances();
        return instances.Any(i => i.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase)
                               || i.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<bool> CheckCommandLineLaunchAsync(string[]? args)
    {
        if (args == null || args.Length < 2 || !args[0].Equals("--launch", StringComparison.OrdinalIgnoreCase))
            return false;

        var targetId = args[1].Trim('\"');
        var instances = GetInstances?.Invoke() ?? _instanceService.GetInstances();
        var match = instances.FirstOrDefault(i => i.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase))
                 ?? instances.FirstOrDefault(i => i.Name.Equals(targetId, StringComparison.OrdinalIgnoreCase));

        if (match == null)
        {
            StatusText = string.Format(L10n.T("mw_status_profile_missing"), targetId);
            return false;
        }

        string? extraArgs = null;
        if (args.Length >= 4 && args[2].Equals("--quickPlaySingleplayer", StringComparison.OrdinalIgnoreCase))
        {
            var worldFolder = args[3];
            if (!IsValidQuickPlayWorldFolder(match.Path, worldFolder))
            {
                LauncherLog.Warn($"Rejected invalid quick-play world folder argument for '{match.Name}'.");
                return false;
            }
            extraArgs = $"--quickPlaySingleplayer \"{worldFolder}\"";
        }

        return await LaunchSpecificInstanceWithResultAsync(match, extraArgs);
    }

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    internal static bool IsValidQuickPlayWorldFolder(string? instancePath, string? worldFolder)
    {
        if (string.IsNullOrWhiteSpace(instancePath) || string.IsNullOrWhiteSpace(worldFolder))
            return false;
        if (worldFolder is "." or ".." ||
            worldFolder.StartsWith('-') ||
            worldFolder.EndsWith('.') ||
            worldFolder.EndsWith(' ') ||
            worldFolder.IndexOfAny(['"', '\\', '/', ':']) >= 0 ||
            worldFolder.Any(c => c < 0x20 || c == 0x7F))
            return false;

        if (WindowsPathSafety.IsWindowsReservedName(worldFolder))
            return false;

        var savesDir = Path.GetFullPath(Path.Combine(instancePath, "saves"));
        var savesWithSep = Path.TrimEndingDirectorySeparator(savesDir) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(savesDir, worldFolder));
        if (!candidate.StartsWith(savesWithSep, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(candidate) ?? string.Empty),
                           Path.TrimEndingDirectorySeparator(savesDir),
                           StringComparison.OrdinalIgnoreCase))
            return false;
        return Directory.Exists(candidate) && !File.GetAttributes(candidate).HasFlag(FileAttributes.ReparsePoint);
    }

    [RelayCommand]
    public async Task LaunchSpecificInstanceAsync(InstanceModel instance)
    {
        await LaunchSpecificInstanceWithArgsAsync(instance, null);
    }

    public async Task LaunchSpecificInstanceWithArgsAsync(InstanceModel? instance, string? extraArgs)
    {
        _ = await LaunchSpecificInstanceWithResultAsync(instance, extraArgs);
    }

    internal async Task<bool> LaunchSpecificInstanceWithResultAsync(InstanceModel? instance, string? extraArgs)
    {
        var inst = instance ?? GetSelectedInstance?.Invoke();
        if (inst == null) return false;
        SelectInstanceRequested?.Invoke(inst);
        return await LaunchGameWithArgsCoreAsync(extraArgs);
    }

    internal static string? BuildQuickPlayMultiplayerArg(string? mcVersion, string? serverAddress)
    {
        if (string.IsNullOrWhiteSpace(serverAddress))
            return null;

        var cleanAddress = serverAddress.Trim();
        if (cleanAddress.Length == 0 ||
            cleanAddress.StartsWith('-') ||
            cleanAddress.Any(c => char.IsWhiteSpace(c) || c == '"' || c < 0x20 || c == 0x7F))
            return null;

        string host;
        int port = 25565;
        if (cleanAddress.StartsWith('['))
        {
            var closeBracket = cleanAddress.IndexOf(']');
            if (closeBracket <= 1) return null;
            host = cleanAddress[..(closeBracket + 1)];
            if (closeBracket + 1 < cleanAddress.Length)
            {
                if (cleanAddress[closeBracket + 1] != ':') return null;
                var portStr = cleanAddress[(closeBracket + 2)..];
                if (!int.TryParse(portStr, out port) || port is < 1 or > 65535) return null;
            }
            var inner = host[1..^1];
            if (inner.Length == 0 || !inner.All(c => Uri.IsHexDigit(c) || c is ':' or '.')) return null;
        }
        else
        {
            var colonIdx = cleanAddress.IndexOf(':');
            if (colonIdx >= 0)
            {
                if (cleanAddress.IndexOf(':', colonIdx + 1) >= 0) return null;
                host = cleanAddress[..colonIdx];
                var portStr = cleanAddress[(colonIdx + 1)..];
                if (!int.TryParse(portStr, out port) || port is < 1 or > 65535) return null;
            }
            else
            {
                host = cleanAddress;
            }
            if (host.Length == 0 || host.StartsWith('-') || !host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
                return null;
        }

        bool modernQuickPlay = true;
        if (!string.IsNullOrWhiteSpace(mcVersion))
        {
            modernQuickPlay = false;
            var parts = mcVersion.Split('.');
            if (int.TryParse(parts[0], out var major))
            {
                if (major >= 2)
                {
                    modernQuickPlay = true;
                }
                else if (major == 1 && parts.Length > 1 && int.TryParse(parts[1], out var minor))
                {
                    modernQuickPlay = minor >= 20;
                }
            }
        }

        if (modernQuickPlay)
            return $"--quickPlayMultiplayer \"{cleanAddress}\"";

        return $"--server {host} --port {port}";
    }

    [RelayCommand]
    public void KillInstance(InstanceModel? instance)
    {
        StopInstance(instance ?? GetSelectedInstance?.Invoke());
    }

    public void LoadFromConfig(LauncherConfigData cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.JvmArgs)) JvmArgs = cfg.JvmArgs;
        if (cfg.MinRamMb > 0) MinRamMb = cfg.MinRamMb;
        if (cfg.RamMb > 0) RamMb = cfg.RamMb;
        if (!string.IsNullOrWhiteSpace(cfg.LaunchBehavior)) SelectedLaunchBehavior = cfg.LaunchBehavior;
        if (cfg.GameWidth > 0) GameWidth = cfg.GameWidth;
        if (cfg.GameHeight > 0) GameHeight = cfg.GameHeight;
        IsFullscreen = cfg.IsFullscreen;
        if (!string.IsNullOrWhiteSpace(cfg.CustomJavaPath)) CustomJavaPath = cfg.CustomJavaPath;
        OptiFineMirrorWarningAccepted = cfg.OptiFineMirrorWarningAccepted;
    }

    public void ApplyToConfig(LauncherConfigData cfg)
    {
        cfg.JvmArgs = JvmArgs;
        cfg.MinRamMb = MinRamMb;
        cfg.RamMb = RamMb;
        cfg.LaunchBehavior = SelectedLaunchBehavior;
        cfg.GameWidth = GameWidth;
        cfg.GameHeight = GameHeight;
        cfg.IsFullscreen = IsFullscreen;
        cfg.CustomJavaPath = CustomJavaPath;
        cfg.OptiFineMirrorWarningAccepted = OptiFineMirrorWarningAccepted;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }
}
