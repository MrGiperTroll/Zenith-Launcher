using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Plugins;

public sealed partial class PluginManager
{
    public async Task<bool> InstallFromFileAsync(string sourceFilePath)
    {
        EnsureHost();
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return false;

        return await InstallMultipleFromFilesAsync([sourceFilePath]) > 0;
    }

    public async Task<int> InstallMultipleFromFilesAsync(IReadOnlyList<string> sourceFilePaths)
    {
        EnsureHost();
        if (sourceFilePaths == null || sourceFilePaths.Count == 0)
            return 0;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validCandidates = new List<(string FullPath, IPluginRuntime Runtime)>();
        int unsupportedCount = 0;

        foreach (var rawPath in sourceFilePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                continue;

            var fullSource = Path.GetFullPath(rawPath);
            if (!seen.Add(fullSource))
                continue;

            var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(fullSource));
            if (runtime == null)
            {
                unsupportedCount++;
                continue;
            }

            validCandidates.Add((fullSource, runtime));
        }

        if (validCandidates.Count == 0)
        {
            if (unsupportedCount > 0)
                _host!.ShowToast(L10n.T("plugins_unsupported_file"));
            return 0;
        }

        int installedCount = 0;
        string lastInstalledName = string.Empty;
        bool watcherSuppressed = false;

        try
        {
            for (int i = 0; i < validCandidates.Count; i++)
            {
                var (fullSource, runtime) = validCandidates[i];

                // Probe statically without executing untrusted JS or loading untrusted .NET assemblies!
                var probe = runtime.ProbeMetadata(fullSource);
                var manifest = probe.Manifest;
                var requestedPerms = PluginPermissions.Normalize(manifest.Permissions);

                var accepted = await RequestTrustAsync(
                    manifest.Id,
                    manifest.Name,
                    manifest.FileName,
                    fullSource,
                    manifest.FileHash,
                    manifest.RuntimeKind,
                    isFileInstall: true,
                    isHashChanged: false,
                    hasNewPermissions: requestedPerms.Count > 0,
                    requestedPermissions: requestedPerms,
                    batchIndex: i + 1,
                    batchTotal: validCandidates.Count);

                if (!accepted)
                    continue;

                if (!watcherSuppressed)
                {
                    BeginSuppressWatcher();
                    watcherSuppressed = true;
                }

                Directory.CreateDirectory(ZenithPaths.PluginsDir);
                var destPath = Path.Combine(ZenithPaths.PluginsDir, manifest.FileName);
                if (!string.Equals(fullSource, Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(fullSource, destPath, overwrite: true);
                    CopySidecarFilesIfManaged(fullSource, destPath, manifest.RuntimeKind);
                }

                var installedHash = JsPluginRuntime.ComputeFileSha256(destPath);
                lock (_stateLock)
                {
                    _stateStore = LoadStateStore();
                    _stateStore.Plugins[manifest.Id] = new PluginStateEntry
                    {
                        Id = manifest.Id,
                        FileName = manifest.FileName,
                        Enabled = true,
                        TrustAccepted = true,
                        AcceptedHash = installedHash,
                        GrantedPermissions = new List<string>(requestedPerms),
                        RequestedPermissions = new List<string>(requestedPerms)
                    };
                    SaveStateStore(_stateStore);
                }

                installedCount++;
                lastInstalledName = manifest.Name;
            }

            if (installedCount > 0)
            {
                ReloadPlugins();
                var toastMsg = installedCount == 1
                    ? string.Format(L10n.T("plugins_installed_toast"), lastInstalledName)
                    : string.Format(L10n.T("plugins_installed_batch_toast"), installedCount);
                _host!.ShowToast(toastMsg);
            }
        }
        finally
        {
            if (watcherSuppressed)
                EndSuppressWatcher();
        }

        return installedCount;
    }

    public async Task<bool> SetPluginEnabledAsync(string pluginId, bool enabled)
    {
        EnsureHost();
        var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (vm == null)
            return false;

        if (!enabled)
        {
            PluginUiDispatch.Run(() => vm.CustomSettingsView = null);

            IReadOnlyList<PluginProfileMenuItem> menuItems;
            lock (_stateLock)
            {
                if (_stateStore.Plugins.TryGetValue(vm.Id, out var st))
                {
                    st.Enabled = false;
                    SaveStateStore(_stateStore);
                }

                if (_loadedInstances.Remove(vm.Id, out var loaded))
                {
                    PluginUiDispatch.Run(() => vm.CustomSettingsView = null);
                    try { loaded.Dispose(); } catch { /* ignore dispose errors */ }
                }

                _slotRegistry.ClearPluginSlots(vm.Id);
                DiscordPresenceService.ClearPluginOverride(vm.Id);
                menuItems = BuildProfileMenuItemsLocked();
            }

            PluginUiDispatch.Run(() =>
            {
                vm.SetEnabledSilent(false);
                vm.Status = PluginLoadStatus.Disabled;
                vm.RefreshSettingsUiState();
                ApplyProfileMenuItems(menuItems);
                NotifyCollectionSummaries();
                PluginFilterStateInvalidated?.Invoke();
            });
            return true;
        }

        if (!File.Exists(vm.SourcePath))
        {
            ReloadPlugins();
            return false;
        }

        var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(vm.SourcePath));
        var probe = runtime?.ProbeMetadata(vm.SourcePath);
        var currentHash = probe?.Manifest.FileHash ?? JsPluginRuntime.ComputeFileSha256(vm.SourcePath);
        var requestedPerms = PluginPermissions.Normalize(probe?.Manifest.Permissions);

        bool needsTrustPrompt;
        bool hashChanged = false;
        bool hasNewPerms = false;

        lock (_stateLock)
        {
            _stateStore = LoadStateStore();
            if (_stateStore.Plugins.TryGetValue(vm.Id, out var existing))
            {
                var sameHash = existing.TrustAccepted &&
                               !string.IsNullOrEmpty(existing.AcceptedHash) &&
                               string.Equals(existing.AcceptedHash, currentHash, StringComparison.OrdinalIgnoreCase);

                var knownRequested = new HashSet<string>(existing.RequestedPermissions ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
                hasNewPerms = requestedPerms.Any(p => !knownRequested.Contains(p));
                hashChanged = !string.IsNullOrEmpty(existing.AcceptedHash) &&
                              !string.Equals(existing.AcceptedHash, currentHash, StringComparison.OrdinalIgnoreCase);

                needsTrustPrompt = !sameHash || hasNewPerms;
            }
            else
            {
                needsTrustPrompt = true;
                hasNewPerms = requestedPerms.Count > 0;
            }
        }

        if (needsTrustPrompt)
        {
            PluginUiDispatch.Run(() =>
            {
                vm.SetEnabledSilent(false);
                vm.NeedsTrust = true;
                vm.Status = PluginLoadStatus.NeedsTrustConfirmation;
            });

            var confirmed = await RequestTrustAsync(
                vm.Id,
                vm.Name,
                vm.FileName,
                vm.SourcePath,
                currentHash,
                vm.RuntimeKind,
                isFileInstall: false,
                isHashChanged: hashChanged,
                hasNewPermissions: hasNewPerms,
                requestedPermissions: requestedPerms);

            if (!confirmed)
                return false;
        }

        lock (_stateLock)
        {
            _stateStore = LoadStateStore();
            _stateStore.Plugins.TryGetValue(vm.Id, out var prev);

            List<string> finalGranted = !needsTrustPrompt && prev != null
                ? PluginPermissions.Normalize(prev.GrantedPermissions)
                : new List<string>(requestedPerms);

            _stateStore.Plugins[vm.Id] = new PluginStateEntry
            {
                Id = vm.Id,
                FileName = vm.FileName,
                Enabled = true,
                TrustAccepted = true,
                AcceptedHash = currentHash,
                GrantedPermissions = finalGranted,
                RequestedPermissions = new List<string>(requestedPerms)
            };
            SaveStateStore(_stateStore);
        }

        ReloadPlugins();
        return true;
    }

    public Task SetPluginPermissionAsync(string pluginId, string permission, bool granted)
    {
        EnsureHost();
        if (string.IsNullOrWhiteSpace(pluginId) || string.IsNullOrWhiteSpace(permission))
            return Task.CompletedTask;

        var normalizedPerm = permission.Trim().ToLowerInvariant();
        lock (_stateLock)
        {
            _stateStore = LoadStateStore();
            if (!_stateStore.Plugins.TryGetValue(pluginId, out var state))
                return Task.CompletedTask;

            state.GrantedPermissions = PluginPermissions.Normalize(state.GrantedPermissions);
            if (granted)
            {
                if (!state.GrantedPermissions.Contains(normalizedPerm, StringComparer.OrdinalIgnoreCase))
                    state.GrantedPermissions.Add(normalizedPerm);
            }
            else
            {
                state.GrantedPermissions.RemoveAll(p => string.Equals(p, normalizedPerm, StringComparison.OrdinalIgnoreCase));
            }

            SaveStateStore(_stateStore);
        }

        RecordAudit(
            pluginId,
            granted ? "perm.grant" : "perm.revoke",
            $"{(granted ? "Granted" : "Revoked")} '{normalizedPerm}'",
            granted ? PluginAuditOutcome.Allowed : PluginAuditOutcome.Denied);

        return Task.CompletedTask;
    }

    public void RemovePlugin(string pluginId)
    {
        EnsureHost();
        PluginEntryViewModel? vm;
        string? sourcePath = null;

        lock (_stateLock)
        {
            vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            if (vm != null)
            {
                PluginUiDispatch.Run(() => vm.CustomSettingsView = null);
                sourcePath = vm.SourcePath;
            }

            if (_loadedInstances.Remove(pluginId, out var active))
            {
                try { active.Dispose(); } catch { /* ignore */ }
            }

            _slotRegistry.ClearPluginSlots(pluginId);
            DiscordPresenceService.ClearPluginOverride(pluginId);

            _stateStore = LoadStateStore();
            _stateStore.Plugins.Remove(pluginId);
            SaveStateStore(_stateStore);
        }

        lock (_auditLock)
        {
            _auditLogs.Remove(pluginId);
        }

        BeginSuppressWatcher();
        try
        {
            if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
            {
                try
                {
                    var fullSource = Path.GetFullPath(sourcePath);
                    var pluginsRoot = Path.GetFullPath(ZenithPaths.PluginsDir)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var parentDir = Path.GetDirectoryName(fullSource);

                    File.Delete(fullSource);
                    foreach (var ext in new[] { ".plugin.json", ".deps.json", ".pdb" })
                    {
                        var sidecar = Path.ChangeExtension(fullSource, ext);
                        if (File.Exists(sidecar))
                            File.Delete(sidecar);
                    }

                    if (!string.IsNullOrWhiteSpace(parentDir) &&
                        !string.Equals(parentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), pluginsRoot, StringComparison.OrdinalIgnoreCase) &&
                        parentDir.StartsWith(pluginsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                        Directory.Exists(parentDir) &&
                        !Directory.EnumerateFileSystemEntries(parentDir).Any())
                    {
                        Directory.Delete(parentDir, recursive: false);
                    }
                }
                catch (Exception ex)
                {
                    LauncherLog.Error($"[PluginManager] Failed to delete plugin file '{sourcePath}': {ex.Message}");
                }
            }

            ReloadPlugins();
        }
        finally
        {
            EndSuppressWatcher();
        }
        if (vm != null)
            _host!.ShowToast(string.Format(L10n.T("plugins_removed_toast"), vm.Name));
    }

    private async Task<bool> RequestTrustAsync(
        string pluginId,
        string displayName,
        string fileName,
        string sourcePath,
        string fileHash,
        PluginRuntimeKind runtimeKind,
        bool isFileInstall,
        bool isHashChanged,
        bool hasNewPermissions,
        IReadOnlyList<string> requestedPermissions,
        int batchIndex = 1,
        int batchTotal = 1)
    {
        var handler = TrustConfirmationHandler;
        if (handler == null)
            return false;

        var request = new PluginTrustRequest
        {
            PluginId = pluginId,
            DisplayName = displayName,
            FileName = fileName,
            SourcePath = sourcePath,
            FileHash = fileHash,
            RuntimeKind = runtimeKind,
            IsFileInstall = isFileInstall,
            IsHashChanged = isHashChanged,
            HasNewPermissions = hasNewPermissions,
            RequestedPermissions = requestedPermissions,
            BatchIndex = batchIndex,
            BatchTotal = batchTotal,
            Completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        return await handler(request);
    }

    private static void CopySidecarFilesIfManaged(string sourceDll, string destDll, PluginRuntimeKind kind)
    {
        if (kind != PluginRuntimeKind.ManagedDll)
            return;

        foreach (var ext in new[] { ".plugin.json", ".deps.json", ".pdb" })
        {
            var srcSidecar = Path.ChangeExtension(sourceDll, ext);
            if (File.Exists(srcSidecar))
            {
                var dstSidecar = Path.ChangeExtension(destDll, ext);
                File.Copy(srcSidecar, dstSidecar, overwrite: true);
            }
        }
    }
}
