using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Shell;

internal sealed class LauncherConfigQueue(
    Func<LauncherConfigData> capture, Func<bool> canCapture, Action<Action> post,
    Func<bool> checkAccess, Action<Exception> reportFailure, Plugins.PluginOperations? operations = null)
{
    private readonly string _configPath = ZenithPaths.ConfigFilePath;
    private readonly object _configDiskGate = new();
    private readonly object _configDebounceGate = new();
    private CancellationTokenSource? _configDebounceCts;
    private bool _hasPendingDebouncedConfigSave;
    private sealed record ConfigWrite(string Path, string Json, LauncherConfigData Snapshot, PluginApi.PluginOperation? Operation);
    private ConfigWrite? _pendingConfig;
    private Exception? _loadFailure;

    public bool HasLoadFailure => _loadFailure != null;

    private bool _isSavingConfig;

    public LauncherConfigData? Load()
    {
        lock (_configDiskGate)
        {
            _loadFailure = null;
            try
            {
                if (LauncherConfigData.CachedCopy(_configPath) is { } cached) return cached;
                string json;
                try { json = File.ReadAllText(_configPath); }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }

                try
                {
                    var loaded = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.LauncherConfigData)
                        ?? throw new JsonException();
                    loaded.CurseForgeApiKey = LauncherConfigData.UnprotectSecret(loaded.CurseForgeApiKey);
                    return loaded;
                }
                catch (JsonException ex)
                {
                    var backup = $"{_configPath}.{Guid.NewGuid():N}.bak";
                    File.Copy(_configPath, backup);
                    LauncherLog.Error($"Invalid launcher configuration preserved at '{backup}'", ex);
                    return new LauncherConfigData();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _loadFailure = ex;
                LauncherLog.Error("Cannot load launcher configuration", ex);
                return null;
            }
        }
    }

    public void SaveLauncherConfig(bool flushSync = false)
    {
        if (!canCapture() || _isSavingConfig) return;

        if (!flushSync)
        {
            CancellationTokenSource cts;
            CancellationToken token;
            lock (_configDebounceGate)
            {
                try { _configDebounceCts?.Cancel(); _configDebounceCts?.Dispose(); } catch { }
                cts = new CancellationTokenSource();
                token = cts.Token;
                _configDebounceCts = cts;
                _hasPendingDebouncedConfigSave = true;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(280, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) return;
                    post(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        lock (_configDebounceGate)
                        {
                            if (!ReferenceEquals(_configDebounceCts, cts) || !_hasPendingDebouncedConfigSave)
                                return;
                            _hasPendingDebouncedConfigSave = false;
                            try { _configDebounceCts.Dispose(); } catch { }
                            _configDebounceCts = null;
                        }
                        if (CaptureAndQueueConfigSnapshot())
                            _ = Task.Run(FlushConfigWithRetryAsync);
                    });
                }
                catch (OperationCanceledException) { }
            }, token);
            return;
        }

        CancelPendingConfigDebounce();
        CaptureAndQueueConfigSnapshot();
        FlushPendingConfigSave(syncToDisk: true);
    }

    public void CancelPendingConfigDebounce()
    {
        lock (_configDebounceGate)
        {
            _hasPendingDebouncedConfigSave = false;
            if (_configDebounceCts != null)
            {
                try { _configDebounceCts.Cancel(); _configDebounceCts.Dispose(); } catch { }
                _configDebounceCts = null;
            }
        }
    }

    private bool CaptureAndQueueConfigSnapshot()
    {
        if (!canCapture() || _isSavingConfig) return false;

        _isSavingConfig = true;
        try
        {
            var configData = capture();
            var op = operations?.Begin(PluginApi.PluginOperationKind.ConfigSave, subject: "language", value: configData.Language);
            if (op != null) configData.Language = op.Value;
            var forDisk = configData.ShallowClone();
            forDisk.CurseForgeApiKey = LauncherConfigData.ProtectSecret(forDisk.CurseForgeApiKey);
            var json = JsonSerializer.Serialize(forDisk, LauncherJsonContext.Default.LauncherConfigData);
            PluginApi.PluginOperation? supersededOp;
            lock (_configDiskGate)
            {
                supersededOp = _pendingConfig?.Operation;
                _pendingConfig = new ConfigWrite(_configPath, json, configData, op);
            }
            if (supersededOp != null)
                operations?.Complete(supersededOp);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            reportFailure(ex);
            return false;
        }
        finally
        {
            _isSavingConfig = false;
        }
    }

    private async Task FlushConfigWithRetryAsync()
    {
        if (TryWriteConfig(syncToDisk: false)) return;
        // One bounded retry. A persistent failure remains queued for the next explicit flush.
        await Task.Delay(500).ConfigureAwait(false);
        TryWriteConfig(syncToDisk: false);
    }

    public void FlushPendingConfigSave(bool syncToDisk = true)
    {
        // Only a synchronous UI flush can consume a debounce that has no snapshot yet.
        if (syncToDisk && checkAccess())
        {
            bool shouldCapture;
            lock (_configDebounceGate)
            {
                shouldCapture = _hasPendingDebouncedConfigSave;
                if (shouldCapture) CancelPendingConfigDebounce();
            }
            if (shouldCapture) CaptureAndQueueConfigSnapshot();
        }
        TryWriteConfig(syncToDisk);
    }

    private bool TryWriteConfig(bool syncToDisk)
    {
        PluginApi.PluginOperation? completed;
        lock (_configDiskGate)
        {
            if (_pendingConfig is not { } write) return true;
            if (_loadFailure != null)
            {
                // A snapshot captured from startup defaults must not survive a later successful load.
                var droppedOp = _pendingConfig.Operation;
                _pendingConfig = null;
                reportFailure(_loadFailure);
                if (droppedOp != null)
                    operations?.Complete(droppedOp);
                return false;
            }
            try
            {
                AtomicFileWriter.WriteAllText(write.Path, write.Json, flushToDisk: syncToDisk);
                LauncherConfigData.UpdateCache(write.Snapshot, write.Path);
                _pendingConfig = null;
                completed = write.Operation;
            }
            catch (Exception ex)
            {
                reportFailure(ex);
                return false;
            }
        }
        operations?.Complete(completed);
        return true;
    }

    public static string NormalizeStoredLanguage(string stored)
    {
        var trimmed = (stored ?? "").Trim();
        return trimmed switch
        {
            "English" or "en" => "English",
            "Українська" or "uk" => "Українська",
            "Русский" or "ru" => "Русский",
            "Türkçe" or "tr" => "Türkçe",
            "Deutsch" or "de" => "Deutsch",
            "Français" or "fr" => "Français",
            "Español" or "es" => "Español",
            "Português (Brasil)" or "pt-BR" or "pt-br" or "pt" => "Português (Brasil)",
            "Polski" or "pl" => "Polski",
            "Auto" or "auto" => "Auto",
            _ => Localization.ExtraLanguages.Find(trimmed)?.NativeName ?? "Auto"
        };
    }
}
