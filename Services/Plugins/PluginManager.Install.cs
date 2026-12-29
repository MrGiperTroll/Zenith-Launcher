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
                var sourceFileName = Path.GetFileName(fullSource);
                if (string.IsNullOrWhiteSpace(sourceFileName) ||
                    sourceFileName.Contains("..", StringComparison.Ordinal) ||
                    sourceFileName.Contains(':', StringComparison.Ordinal))
                {
                    LauncherLog.Warn($"[PluginManager] Rejected unsafe plugin filename '{fullSource}'.");
                    continue;
                }

                Directory.CreateDirectory(ZenithPaths.PluginsDir);
                var stagingDir = Path.Combine(ZenithPaths.PluginsDir, $".staging-{Guid.NewGuid():N}");
                try
                {
                    Directory.CreateDirectory(stagingDir);
                    var stagedPath = Path.Combine(stagingDir, sourceFileName);
                    File.Copy(fullSource, stagedPath, overwrite: true);
                    CopySidecarFilesIfManaged(fullSource, stagedPath, runtime.Kind);

                    // Probe statically on the private staged snapshot so source mutations cannot race trust/hash verification.
                    var probe = runtime is DotNetPluginRuntime dotNet
                        ? dotNet.ProbeMetadata(stagedPath, includeAllSubfolderArtifacts: false)
                        : runtime.ProbeMetadata(stagedPath);
                    var manifest = probe.Manifest;
                    var requestedPerms = PluginPermissions.Normalize(manifest.Permissions);

                    if (HasInstallCollision(manifest.Id, manifest.FileName, runtime, out var collisionReason))
                    {
                        LauncherLog.Warn($"[PluginManager] Refused plugin install '{manifest.FileName}': {collisionReason}");
                        continue;
                    }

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

                    var stagedHash = ComputeInstalledPluginHash(runtime, stagedPath);
                    if (!string.Equals(stagedHash, manifest.FileHash, StringComparison.OrdinalIgnoreCase))
                    {
                        LauncherLog.Warn($"[PluginManager] Aborted install of '{manifest.FileName}': staged file hash changed.");
                        continue;
                    }

                    if (!watcherSuppressed)
                    {
                        BeginSuppressWatcher();
                        watcherSuppressed = true;
                    }

                    var destPath = Path.Combine(ZenithPaths.PluginsDir, manifest.FileName);
                    var copiedPaths = new List<string>();
                    bool isSameDest = string.Equals(fullSource, Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase);

                    lock (_stateLock)
                    {
                        _stateStore = LoadStateStore();
                        if (_stateStoreLoadFailed)
                        {
                            LauncherLog.Warn($"[PluginManager] Aborted install of '{manifest.FileName}': plugins_state.json could not be loaded safely.");
                            continue;
                        }

                        if (HasInstallCollisionLocked(manifest.Id, manifest.FileName, runtime, out var postAcceptCollision))
                        {
                            LauncherLog.Warn($"[PluginManager] Refused plugin install '{manifest.FileName}': {postAcceptCollision}");
                            continue;
                        }

                        var oldFileBackups = new List<(string Original, string Backup)>();
                        string? oldEntryPathToRetire = null;
                        if (_stateStore.Plugins.TryGetValue(manifest.Id, out var prevState) &&
                            !string.IsNullOrWhiteSpace(prevState.FileName) &&
                            !string.Equals(prevState.FileName, manifest.FileName, StringComparison.OrdinalIgnoreCase))
                        {
                            var pluginsRoot = Path.GetFullPath(ZenithPaths.PluginsDir)
                                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                            var candidateOld = Path.GetFullPath(Path.Combine(pluginsRoot, prevState.FileName));
                            if (candidateOld.StartsWith(pluginsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(candidateOld, Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase) &&
                                File.Exists(candidateOld) &&
                                (File.GetAttributes(candidateOld) & FileAttributes.ReparsePoint) == 0)
                            {
                                oldEntryPathToRetire = candidateOld;
                            }
                        }

                        var backups = new List<(string Original, string Backup)>();
                        if (!isSameDest)
                        {
                            BackupIfExists(destPath, backups);
                            CopyFileAtomically(stagedPath, destPath);
                            copiedPaths.Add(destPath);
                            foreach (var (_, dstSidecar) in GetSidecarCandidates(stagedPath, destPath, manifest.RuntimeKind))
                                BackupIfExists(dstSidecar, backups);
                            CopySidecarFilesAtomically(stagedPath, destPath, manifest.RuntimeKind, copiedPaths);
                        }

                        var installedHash = ComputeInstalledPluginHash(runtime, destPath);
                        if (!string.Equals(installedHash, manifest.FileHash, StringComparison.OrdinalIgnoreCase))
                        {
                            foreach (var copied in copiedPaths)
                            {
                                try { if (File.Exists(copied)) File.Delete(copied); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                            }
                            foreach (var (orig, bak) in backups)
                            {
                                try { if (File.Exists(bak)) FileRetry.MoveFile(bak, orig, overwrite: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                            }
                            LauncherLog.Error($"[PluginManager] Aborted install of '{manifest.FileName}': installed hash mismatch.");
                            continue;
                        }

                        if (oldEntryPathToRetire != null)
                        {
                            RetireFileAndSidecars(oldEntryPathToRetire, manifest.RuntimeKind, oldFileBackups);
                        }

                        try
                        {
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
                        catch
                        {
                            foreach (var (orig, bak) in oldFileBackups)
                            {
                                try { if (File.Exists(bak)) FileRetry.MoveFile(bak, orig, overwrite: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                            }
                            throw;
                        }

                        foreach (var (_, bak) in backups)
                        {
                            try { if (File.Exists(bak)) File.Delete(bak); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        }
                        foreach (var (_, bak) in oldFileBackups)
                        {
                            try { if (File.Exists(bak)) File.Delete(bak); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        }
                    }

                    installedCount++;
                    lastInstalledName = manifest.Name;
                }
                finally
                {
                    if (Directory.Exists(stagingDir))
                    {
                        try { Directory.Delete(stagingDir, recursive: true); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }

            if (installedCount > 0)
            {
                await ReloadPluginsAsync();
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
            PluginUiDispatch.Invoke(() => vm.CustomSettingsView = null);

            Retirement? retirement;
            IReadOnlyList<PluginProfileMenuItem> menuItems;
            lock (_stateLock)
            {
                if (_stateStore.Plugins.TryGetValue(vm.Id, out var st))
                {
                    st.Enabled = false;
                    SaveStateStore(_stateStore);
                }

                retirement = DetachLocked(vm.Id);
                menuItems = BuildProfileMenuItemsLocked();
            }

            if (retirement != null)
            {
                // For a quiescent plugin await complete rollback. An entered callback
                // may be the caller of disable itself, so never await its own drain.
                var quiescent = retirement.Drain.IsCompleted;
                var finish = FinishRetirementAsync(retirement);
                if (quiescent) await finish;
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

        lock (_stateLock) if (_retiring.ContainsKey(vm.Id)) return false;

        if (!File.Exists(vm.SourcePath))
        {
            ReloadPlugins();
            return false;
        }

        var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(vm.SourcePath));
        var probe = runtime?.ProbeMetadata(vm.SourcePath);
        if (probe != null && !string.Equals(probe.Manifest.Id, vm.Id, StringComparison.OrdinalIgnoreCase))
        {
            LauncherLog.Warn($"[PluginManager] Refusing to enable '{vm.Id}': file now reports ID '{probe.Manifest.Id}'.");
            ReloadPlugins();
            return false;
        }
        var currentHash = probe?.Manifest.FileHash ?? (runtime != null ? ComputeInstalledPluginHash(runtime, vm.SourcePath) : JsPluginRuntime.ComputeFileSha256(vm.SourcePath));
        var requestedPerms = PluginPermissions.Normalize(probe?.Manifest.Permissions);

        bool needsTrustPrompt;
        bool hashChanged = false;
        bool hasNewPerms = false;

        lock (_stateLock)
        {
            _stateStore = LoadStateStore();
            if (_stateStoreLoadFailed)
            {
                LauncherLog.Warn($"[PluginManager] Refusing to enable '{vm.Id}': plugins_state.json could not be loaded safely.");
                return false;
            }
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
            if (_stateStoreLoadFailed)
            {
                LauncherLog.Warn($"[PluginManager] Refusing to persist enable state for '{vm.Id}': plugins_state.json could not be loaded safely.");
                return false;
            }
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

        await ReloadPluginsAsync();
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
            if (_stateStoreLoadFailed)
                return Task.CompletedTask;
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
        var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (vm != null)
            PluginUiDispatch.Invoke(() => vm.CustomSettingsView = null);

        Retirement? retirement;
        string? sourcePath = null;
        lock (_stateLock)
        {
            vm ??= Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            if (vm != null)
                sourcePath = vm.SourcePath;

            retirement = DetachLocked(pluginId);

            _stateStore = LoadStateStore();
            _stateStore.Plugins.Remove(pluginId);
            SaveStateStore(_stateStore);
        }

        if (retirement != null) _ = FinishRetirementAsync(retirement);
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
                    foreach (var ext in ManagedSidecarExtensions)
                    {
                        var sidecar = Path.ChangeExtension(fullSource, ext);
                        if (File.Exists(sidecar))
                            File.Delete(sidecar);
                    }

                    if (!string.IsNullOrWhiteSpace(parentDir) &&
                        !string.Equals(parentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), pluginsRoot, StringComparison.OrdinalIgnoreCase) &&
                        parentDir.StartsWith(pluginsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                        Directory.Exists(parentDir))
                    {
                        RemovePinnedBundleArtifactsPreserveData(parentDir);
                        if (!Directory.EnumerateFileSystemEntries(parentDir).Any())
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

    private static readonly string[] ManagedSidecarExtensions =
    [
        ".plugin.json",
        ".deps.json",
        ".runtimeconfig.json",
        ".pdb"
    ];

    private bool HasInstallCollision(string pluginId, string fileName, IPluginRuntime runtime, out string reason)
    {
        lock (_stateLock)
        {
            return HasInstallCollisionLocked(pluginId, fileName, runtime, out reason);
        }
    }

    private bool HasInstallCollisionLocked(string pluginId, string fileName, IPluginRuntime runtime, out string reason)
    {
        var sanitizedFolder = PluginHostFsOperations.SanitizePluginFolderName(pluginId);
        foreach (var entry in _stateStore.Plugins.Values)
        {
            if (string.Equals(entry.Id, pluginId, StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.Equals(entry.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            {
                reason = $"file name '{fileName}' is already registered to plugin '{entry.Id}'.";
                return true;
            }

            if (string.Equals(PluginHostFsOperations.SanitizePluginFolderName(entry.Id), sanitizedFolder, StringComparison.OrdinalIgnoreCase))
            {
                reason = $"sanitized data folder '{sanitizedFolder}' collides with plugin '{entry.Id}'.";
                return true;
            }
        }

        var existingDest = Path.Combine(ZenithPaths.PluginsDir, fileName);
        if (File.Exists(existingDest))
        {
            try
            {
                var existingProbe = runtime.ProbeMetadata(existingDest);
                if (!string.IsNullOrWhiteSpace(existingProbe.Manifest.Id) &&
                    !string.Equals(existingProbe.Manifest.Id, pluginId, StringComparison.OrdinalIgnoreCase))
                {
                    reason = $"existing file '{fileName}' belongs to plugin '{existingProbe.Manifest.Id}'.";
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                reason = $"could not inspect existing file '{fileName}': {ex.Message}";
                return true;
            }
        }

        reason = string.Empty;
        return false;
    }

    private static void CopySidecarFilesIfManaged(string sourceDll, string destDll, PluginRuntimeKind kind)
    {
        if (kind != PluginRuntimeKind.ManagedDll)
            return;

        foreach (var ext in ManagedSidecarExtensions)
        {
            var srcSidecar = Path.ChangeExtension(sourceDll, ext);
            if (File.Exists(srcSidecar) && (File.GetAttributes(srcSidecar) & FileAttributes.ReparsePoint) == 0)
            {
                var dstSidecar = Path.ChangeExtension(destDll, ext);
                File.Copy(srcSidecar, dstSidecar, overwrite: true);
            }
        }
    }

    private static IEnumerable<(string Src, string Dst)> GetSidecarCandidates(string sourceDll, string destDll, PluginRuntimeKind kind)
    {
        if (kind != PluginRuntimeKind.ManagedDll)
            yield break;

        foreach (var ext in ManagedSidecarExtensions)
        {
            var srcSidecar = Path.ChangeExtension(sourceDll, ext);
            if (File.Exists(srcSidecar) && (File.GetAttributes(srcSidecar) & FileAttributes.ReparsePoint) == 0)
                yield return (srcSidecar, Path.ChangeExtension(destDll, ext));
        }
    }

    private static void BackupIfExists(string path, List<(string Original, string Backup)> backups)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            return;

        var backup = $"{path}.{Guid.NewGuid():N}.upgrade.bak";
        File.Copy(path, backup, overwrite: false);
        backups.Add((path, backup));
    }

    private static void RetireFileAndSidecars(string oldEntryPath, PluginRuntimeKind kind, List<(string Original, string Backup)> backups)
    {
        var paths = new List<string> { oldEntryPath };
        if (kind == PluginRuntimeKind.ManagedDll)
        {
            foreach (var ext in ManagedSidecarExtensions)
            {
                var sidecar = Path.ChangeExtension(oldEntryPath, ext);
                if (File.Exists(sidecar) && (File.GetAttributes(sidecar) & FileAttributes.ReparsePoint) == 0)
                    paths.Add(sidecar);
            }
        }

        foreach (var path in paths)
        {
            var backup = $"{path}.{Guid.NewGuid():N}.retire.bak";
            FileRetry.MoveFile(path, backup, overwrite: false);
            backups.Add((path, backup));
        }
    }

    private static void RemovePinnedBundleArtifactsPreserveData(string pluginSubDir)
    {
        if ((new DirectoryInfo(pluginSubDir).Attributes & FileAttributes.ReparsePoint) != 0)
            return;

        var dirsToPrune = new List<string>();
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((pluginSubDir, 0));
        while (stack.Count > 0)
        {
            var (currentDir, depth) = stack.Pop();
            if (depth > 6)
                continue;
            foreach (var file in Directory.EnumerateFiles(currentDir, "*", SearchOption.TopDirectoryOnly))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    continue;
                if (!DotNetPluginRuntime.IsPinnedBundleArtifact(Path.GetFileName(file)))
                    continue;
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            foreach (var sub in Directory.EnumerateDirectories(currentDir, "*", SearchOption.TopDirectoryOnly))
            {
                if ((new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                stack.Push((sub, depth + 1));
                dirsToPrune.Add(sub);
            }
        }

        for (int i = dirsToPrune.Count - 1; i >= 0; i--)
        {
            try
            {
                if (Directory.Exists(dirsToPrune[i]) && !Directory.EnumerateFileSystemEntries(dirsToPrune[i]).Any())
                    Directory.Delete(dirsToPrune[i], recursive: false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void CopySidecarFilesAtomically(string sourceDll, string destDll, PluginRuntimeKind kind, List<string> copiedPaths)
    {
        foreach (var (srcSidecar, dstSidecar) in GetSidecarCandidates(sourceDll, destDll, kind))
        {
            CopyFileAtomically(srcSidecar, dstSidecar);
            copiedPaths.Add(dstSidecar);
        }
    }
}
