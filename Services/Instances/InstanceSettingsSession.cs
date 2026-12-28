using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Instances;

internal sealed record InstanceSettingsSnapshot(
    bool OverrideJava, string SelectedJavaMode, string CustomJavaPath,
    bool OverrideArgs, string JvmArgs, bool OverrideMemory, int RamMb,
    bool OverrideWindow, int GameWidth, int GameHeight, bool IsFullscreen,
    bool LogsFollowOutput, bool LogsWrapLines, bool LogsShowSystemMessages, bool LogsFullJava)
{
    public void Apply(InstanceModel instance)
    {
        // Null means inherit the global setting, even when the editor displays a default.
        instance.CustomJavaPath = OverrideJava && SelectedJavaMode == "Custom" && !string.IsNullOrWhiteSpace(CustomJavaPath)
            ? CustomJavaPath.Trim() : null;
        instance.JavaMode = OverrideJava ? SelectedJavaMode : null;
        instance.JvmArgs = OverrideArgs && !string.IsNullOrWhiteSpace(JvmArgs) ? JvmArgs : null;
        instance.RamMb = OverrideMemory ? RamMb : null;
        instance.GameWidth = OverrideWindow ? GameWidth : null;
        instance.GameHeight = OverrideWindow ? GameHeight : null;
        instance.IsFullscreen = OverrideWindow ? IsFullscreen : null;

        instance.LogsFollowOutput = LogsFollowOutput;
        instance.LogsWrapLines = LogsWrapLines;
        instance.LogsShowSystemMessages = LogsShowSystemMessages;
        instance.LogsFullJava = LogsFullJava;
    }
}

internal sealed class InstanceSettingsSession(InstanceModel instance, IInstanceService instances,
    Func<InstanceSettingsSnapshot> capture) : IDisposable
{
    private bool _disposed;
    private bool _hasPendingSettingsSave;
    private long _saveAttempt;
    private readonly object _settingsSaveGate = new();
    private CancellationTokenSource? _settingsSaveCts;

    public (string Mode, string Path, string Args, int Ram) Resolve(LauncherConfigData config) => (
        instance.JavaMode ?? config.JavaMode ?? "Recommended", instance.CustomJavaPath ?? string.Empty,
        instance.JvmArgs ?? config.JvmArgs ?? string.Empty, instance.RamMb ?? EffectiveGlobalRamMb(config));

    public string? ResolveLocalJava(LauncherConfigData config, int requiredMajor)
    {
        var configured = ZenithLauncher.Services.Launch.JavaRuntimeService.GetConfiguredJavaSlot(config, requiredMajor);
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;

        return JavaVersionHelper.FindJavaForVersion(requiredMajor)
            ?? JavaVersionHelper.FindSystemJavaPath();
    }

    public int EffectiveGlobalRamMb(LauncherConfigData config)
    {
        // The only RAM setting the launcher UI exposes is the global slider (RamMb),
        // so an instance without an override must inherit exactly that number.
        if (config.RamMb > 0) return config.RamMb;
        return instance.Version.StartsWith("1.7") || instance.Version.StartsWith("1.8") ? 2048 : 4096;
    }

    public void Schedule()
    {
        if (_disposed) return;

        CancellationToken token;
        lock (_settingsSaveGate)
        {
            _hasPendingSettingsSave = true;
            if (_settingsSaveCts != null)
            {
                _settingsSaveCts.Cancel();
                _settingsSaveCts.Dispose();
            }
            _settingsSaveCts = new CancellationTokenSource();
            token = _settingsSaveCts.Token;
        }

        _ = DebouncedSaveSettingsAsync(token);
    }

    private async Task DebouncedSaveSettingsAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(250, token);
            if (token.IsCancellationRequested || _disposed) return;
            FlushSettings(syncToDisk: false, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed during debounced instance settings save", ex);
        }
    }

    public void FlushSettings(bool syncToDisk = true) => FlushSettings(syncToDisk, CancellationToken.None);

    private void FlushSettings(bool syncToDisk, CancellationToken debounce)
    {
        long attempt;
        lock (_settingsSaveGate)
        {
            if (debounce.IsCancellationRequested || _disposed) return;
            if (_settingsSaveCts != null)
            {
                _settingsSaveCts.Cancel();
                _settingsSaveCts.Dispose();
                _settingsSaveCts = null;
            }
            if (!_hasPendingSettingsSave) return;
            _hasPendingSettingsSave = false;
            attempt = ++_saveAttempt;
        }

        capture().Apply(instance);
        if (syncToDisk)
        {
            try { instances.SaveInstance(instance); }
            catch (OperationCanceledException) { /* A vetoed edit must not be retried. */ }
            catch (Exception ex) { HandleSaveFailure(attempt, ex); }
        }
        else
        {
            _ = SaveSettingsAsync(attempt);
        }
    }

    public void SaveSettings()
    {
        lock (_settingsSaveGate)
        {
            _hasPendingSettingsSave = true;
        }
        FlushSettings(syncToDisk: true);
    }

    private async Task SaveSettingsAsync(long attempt)
    {
        try
        {
            await instances.SaveInstanceAsync(instance);
        }
        catch (OperationCanceledException) { /* A vetoed edit must not be retried. */ }
        catch (Exception ex) { HandleSaveFailure(attempt, ex); }
    }

    private void HandleSaveFailure(long attempt, Exception ex)
    {
        // Retry on the next explicit flush, unless a newer save already superseded this one.
        if (ex is IOException or UnauthorizedAccessException)
        {
            lock (_settingsSaveGate)
            {
                if (attempt == _saveAttempt && !_disposed)
                    _hasPendingSettingsSave = true;
            }
        }
        LauncherLog.Error("Failed to save instance settings", ex);
    }

    public void Dispose()
    {
        if (_disposed) return;
        FlushSettings();
        _disposed = true;
    }
}
