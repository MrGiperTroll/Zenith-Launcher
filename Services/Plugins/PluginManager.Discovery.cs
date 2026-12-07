using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

public sealed partial class PluginManager
{
    public void ReloadPlugins()
    {
        EnsureHost();
        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        SyncPluginsGuideFile();

        lock (_stateLock)
        {
            // Release any custom Avalonia controls owned by collectible ALCs on the UI thread before unloading
            PluginUiDispatch.Run(() =>
            {
                foreach (var p in Plugins)
                    p.CustomSettingsView = null;
            });

            UnloadAllInstancesLocked();
            _stateStore = LoadStateStore();

            var candidates = DiscoverPluginFiles(ZenithPaths.PluginsDir);
            UpdateTrackedPluginSubdirs(candidates);
            var entries = new List<PluginEntryViewModel>();

            foreach (var (filePath, runtime) in candidates)
            {
                var entry = LoadSinglePluginLocked(filePath, runtime, out var activeInstance, out var activeScope);
                entries.Add(entry);
                if (activeInstance != null)
                {
                    if (_loadedInstances.TryGetValue(entry.Id, out var duplicate))
                    {
                        LauncherLog.Warn($"[PluginManager] Duplicate plugin ID '{entry.Id}'; replacing previous instance.");
                        RollbackScopeLocked(entry.Id);
                        try { duplicate.Dispose(); } catch { /* ignore */ }
                    }
                    _loadedInstances[entry.Id] = activeInstance;
                    if (activeScope != null)
                        _scopes[entry.Id] = activeScope;
                }
            }

            SaveStateStore(_stateStore);

            var menuItems = BuildProfileMenuItemsLocked();
            PluginUiDispatch.Run(() =>
            {
                Plugins.Clear();
                foreach (var e in entries.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                    Plugins.Add(e);

                ApplyProfileMenuItems(menuItems);
                NotifyCollectionSummaries();
                PluginFilterStateInvalidated?.Invoke();
            });
        }
    }

    private PluginEntryViewModel LoadSinglePluginLocked(
        string filePath,
        IPluginRuntime runtime,
        out IPluginInstance? activeInstance,
        out PluginLifecycleScope? activeScope)
    {
        activeInstance = null;
        activeScope = null;
        var probe = runtime.ProbeMetadata(filePath);
        var manifest = probe.Manifest;
        var currentHash = manifest.FileHash;
        var requestedPerms = PluginPermissions.Normalize(manifest.Permissions);

        var vm = new PluginEntryViewModel(
            manifest,
            SetPluginEnabledAsync,
            RemovePlugin,
            ClearAuditLog,
            () => PluginFilterStateInvalidated?.Invoke());

        var auditSnapshot = GetAuditLog(manifest.Id);
        vm.SyncAuditEntries(auditSnapshot);

        if (!string.IsNullOrEmpty(probe.ParseError))
        {
            LauncherLog.Error($"[Plugin:{manifest.Id}] Syntax/parse error in '{manifest.FileName}': {probe.ParseError}");
        }

        if (!_stateStore.Plugins.TryGetValue(manifest.Id, out var state))
        {
            state = new PluginStateEntry
            {
                Id = manifest.Id,
                FileName = manifest.FileName,
                Enabled = false,
                TrustAccepted = false,
                AcceptedHash = string.Empty,
                GrantedPermissions = new List<string>(),
                RequestedPermissions = new List<string>(requestedPerms)
            };
            _stateStore.Plugins[manifest.Id] = state;
        }
        else
        {
            state.FileName = manifest.FileName;
            state.GrantedPermissions = PluginPermissions.Normalize(state.GrantedPermissions);
            state.RequestedPermissions = PluginPermissions.Normalize(state.RequestedPermissions);
        }

        var knownRequested = new HashSet<string>(state.RequestedPermissions, StringComparer.OrdinalIgnoreCase);
        var hasNewPermissions = requestedPerms.Any(p => !knownRequested.Contains(p));

        var hashMatches = state.TrustAccepted &&
                          !string.IsNullOrEmpty(state.AcceptedHash) &&
                          string.Equals(state.AcceptedHash, currentHash, StringComparison.OrdinalIgnoreCase);

        if (!hashMatches || hasNewPermissions)
        {
            state.TrustAccepted = false;
            state.Enabled = false;
            if (!hashMatches)
                state.GrantedPermissions.Clear();
            state.RequestedPermissions = new List<string>(requestedPerms);

            vm.SetEnabledSilent(false);
            vm.NeedsTrust = true;
            vm.Status = PluginLoadStatus.NeedsTrustConfirmation;
            vm.LastError = probe.ParseError;
            PopulateSettingsAndPermissionsFromMetadata(vm, manifest.Id, probe.SettingsSchema, manifest.Permissions, state);
            return vm;
        }

        vm.NeedsTrust = false;
        if (!state.Enabled)
        {
            vm.SetEnabledSilent(false);
            vm.Status = PluginLoadStatus.Disabled;
            vm.LastError = probe.ParseError;
            PopulateSettingsAndPermissionsFromMetadata(vm, manifest.Id, probe.SettingsSchema, manifest.Permissions, state);
            return vm;
        }

        vm.SetEnabledSilent(true);

        if (!string.IsNullOrEmpty(probe.ParseError))
        {
            vm.Status = PluginLoadStatus.Error;
            vm.LastError = probe.ParseError;
            PopulateSettingsAndPermissionsFromMetadata(vm, manifest.Id, probe.SettingsSchema, manifest.Permissions, state);
            return vm;
        }

        var scope = new PluginLifecycleScope(manifest.Id);
        try
        {
            var scopedHost = CreateScopedHost(manifest.Id, manifest.RuntimeKind, scope);
            var instance = runtime.Load(filePath, currentHash, scopedHost, RecordPluginRuntimeError);
            activeInstance = instance;
            activeScope = scope;
            vm.ApplyManifest(instance.Manifest);
            vm.Status = PluginLoadStatus.Loaded;
            vm.LastError = null;

            Control? customView = null;
            try
            {
                customView = instance.CreateCustomSettingsView();
            }
            catch (Exception viewEx)
            {
                RecordPluginRuntimeError(instance.Manifest.Id, viewEx);
            }
            vm.CustomSettingsView = customView;

            PopulateSettingsAndPermissionsFromMetadata(vm, instance.Manifest.Id, instance.SettingsSchema, instance.Manifest.Permissions, state);
        }
        catch (Exception ex)
        {
            var bridge = _host as PluginHostBridge;
            scope.ExecuteRollback(bridge?.ModalCoordinator, bridge?.VisualPatchService, bridge?.ThemeService, _slotRegistry);
            LauncherLog.Error($"[Plugin:{manifest.Id}] Failed to load '{manifest.FileName}': {ex}");
            RecordAudit(manifest.Id, "plugin.load", ex.Message, PluginAuditOutcome.Error);
            vm.Status = PluginLoadStatus.Error;
            vm.LastError = ex.Message;
            vm.SyncAuditEntries(GetAuditLog(manifest.Id));
            PopulateSettingsAndPermissionsFromMetadata(vm, manifest.Id, probe.SettingsSchema, manifest.Permissions, state);
        }

        return vm;
    }

    private void PopulateSettingsAndPermissionsFromMetadata(
        PluginEntryViewModel vm,
        string pluginId,
        IReadOnlyList<PluginSettingSchema> settingsSchema,
        IEnumerable<string> declaredPermissions,
        PluginStateEntry state)
    {
        var saved = _host!.LoadPluginConfig(pluginId);
        vm.Settings.Clear();

        foreach (var schema in settingsSchema)
        {
            JsonElement? initial = saved.TryGetValue(schema.Key, out var existing) ? existing : null;
            var item = new PluginSettingItem(
                schema,
                initial,
                onChanged: (key, val) => OnSettingChangedFromUi(pluginId, key, val),
                onButton: key => _ = OnSettingButtonFromUiAsync(pluginId, key));
            vm.Settings.Add(item);
        }

        vm.Permissions.Clear();
        var declared = PluginPermissions.Normalize(declaredPermissions);
        foreach (var perm in declared)
        {
            var isGranted = state.GrantedPermissions.Any(g => string.Equals(g, perm, StringComparison.OrdinalIgnoreCase));
            var permItem = new PluginPermissionItem(
                perm,
                isGranted,
                onChanged: (p, val) => _ = SetPluginPermissionAsync(pluginId, p, val));
            vm.Permissions.Add(permItem);
        }

        vm.RefreshSettingsUiState();
    }

    private void OnSettingChangedFromUi(string pluginId, string key, object? value)
    {
        try
        {
            var current = _host!.LoadPluginConfig(pluginId);
            current[key] = PluginJsonHelper.ToJsonElement(value);
            _host.SavePluginConfig(pluginId, current);

            IPluginInstance? loaded;
            lock (_stateLock)
            {
                _loadedInstances.TryGetValue(pluginId, out loaded);
            }
            loaded?.NotifySettingChanged(key, value);
        }
        catch (Exception ex)
        {
            RecordPluginRuntimeError(pluginId, ex);
        }
    }

    private async Task OnSettingButtonFromUiAsync(string pluginId, string key)
    {
        try
        {
            IPluginInstance? loaded;
            lock (_stateLock)
            {
                _loadedInstances.TryGetValue(pluginId, out loaded);
            }

            if (loaded == null)
            {
                _host!.ShowToast(L10n.T("plugins_enable_to_run_action"));
                return;
            }

            await loaded.InvokeSettingButtonAsync(key);
        }
        catch (Exception ex)
        {
            RecordPluginRuntimeError(pluginId, ex);
        }
    }

    private List<(string FilePath, IPluginRuntime Runtime)> DiscoverPluginFiles(string directory)
    {
        var result = new List<(string, IPluginRuntime)>();
        if (!Directory.Exists(directory))
            return result;

        foreach (var file in Directory.EnumerateFiles(directory, "*.*", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(file));
            if (runtime == null)
                continue;

            if (runtime is DotNetPluginRuntime && !DotNetPluginRuntime.IsManagedPluginEntryAssembly(file))
                continue;

            result.Add((file, runtime));
        }

        // Also discover multi-file .NET plugin bundles placed inside direct subfolders (e.g. plugins/<id>/MyPlugin.dll),
        // skipping helper dependency DLLs and non-plugin files stored inside plugin data directories.
        foreach (var subDir in Directory.EnumerateDirectories(directory)
                     .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var sidecarNames = Directory.EnumerateFiles(subDir, "*.plugin.json", SearchOption.TopDirectoryOnly)
                .Select(p => Path.GetFileName(p)[..^".plugin.json".Length])
                .Where(n => !string.IsNullOrEmpty(n))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var file in Directory.EnumerateFiles(subDir, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(file));
                if (runtime == null)
                    continue;

                if (sidecarNames.Count > 0)
                {
                    var stem = Path.GetFileNameWithoutExtension(file);
                    if (!sidecarNames.Contains(stem))
                        continue;
                }
                else if (runtime is DotNetPluginRuntime && !DotNetPluginRuntime.IsManagedPluginEntryAssembly(file))
                {
                    continue;
                }

                result.Add((file, runtime));
            }
        }

        return result;
    }

    public int SeedBundledPlugins(string? bundledDirOverride = null)
    {
        var sourceRoot = !string.IsNullOrWhiteSpace(bundledDirOverride)
            ? bundledDirOverride
            : Path.Combine(AppContext.BaseDirectory, "BundledPlugins");

        if (!Directory.Exists(sourceRoot))
            return 0;

        var fullSourceRoot = Path.GetFullPath(sourceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var discovered = DiscoverPluginFiles(fullSourceRoot);
        if (discovered.Count == 0)
            return 0;

        int seededCount = 0;
        BeginSuppressWatcher();
        try
        {
            Directory.CreateDirectory(ZenithPaths.PluginsDir);

            lock (_stateLock)
            {
                _stateStore = LoadStateStore();
                var seededSet = new HashSet<string>(_stateStore.SeededBundledPluginIds, StringComparer.OrdinalIgnoreCase);
                bool stateDirty = false;

                foreach (var (sourceFile, runtime) in discovered)
                {
                    PluginMetadataProbeResult probe;
                    try
                    {
                        probe = runtime.ProbeMetadata(sourceFile);
                    }
                    catch (Exception ex)
                    {
                        LauncherLog.Warn($"[PluginManager] Failed probing bundled plugin '{sourceFile}': {ex.Message}");
                        continue;
                    }

                    var manifest = probe.Manifest;
                    if (string.IsNullOrWhiteSpace(manifest.Id) || seededSet.Contains(manifest.Id))
                        continue;

                    var fullSource = Path.GetFullPath(sourceFile);
                    var srcDir = Path.GetDirectoryName(fullSource)!
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    bool inSubfolder = !string.Equals(srcDir, fullSourceRoot, StringComparison.OrdinalIgnoreCase);

                    string destFile;
                    if (inSubfolder)
                    {
                        var relFolder = Path.GetRelativePath(fullSourceRoot, srcDir);
                        var destSubDir = Path.Combine(ZenithPaths.PluginsDir, relFolder);
                        Directory.CreateDirectory(destSubDir);
                        foreach (var entryFile in Directory.EnumerateFiles(srcDir, "*", SearchOption.TopDirectoryOnly))
                        {
                            var targetEntry = Path.Combine(destSubDir, Path.GetFileName(entryFile));
                            if (!File.Exists(targetEntry))
                                File.Copy(entryFile, targetEntry, overwrite: false);
                        }
                        destFile = Path.Combine(destSubDir, Path.GetFileName(fullSource));
                    }
                    else
                    {
                        destFile = Path.Combine(ZenithPaths.PluginsDir, Path.GetFileName(fullSource));
                        if (!File.Exists(destFile))
                        {
                            File.Copy(fullSource, destFile, overwrite: false);
                            CopySidecarFilesIfManaged(fullSource, destFile, manifest.RuntimeKind);
                        }
                    }

                    var installedHash = File.Exists(destFile)
                        ? JsPluginRuntime.ComputeFileSha256(destFile)
                        : manifest.FileHash;
                    var requestedPerms = PluginPermissions.Normalize(manifest.Permissions);

                    seededSet.Add(manifest.Id);
                    _stateStore.SeededBundledPluginIds.Add(manifest.Id);
                    if (!_stateStore.Plugins.ContainsKey(manifest.Id))
                    {
                        _stateStore.Plugins[manifest.Id] = new PluginStateEntry
                        {
                            Id = manifest.Id,
                            FileName = Path.GetFileName(destFile),
                            Enabled = false,
                            TrustAccepted = string.Equals(installedHash, manifest.FileHash, StringComparison.OrdinalIgnoreCase),
                            AcceptedHash = installedHash,
                            GrantedPermissions = new List<string>(requestedPerms),
                            RequestedPermissions = new List<string>(requestedPerms)
                        };
                    }

                    stateDirty = true;
                    seededCount++;
                }

                if (stateDirty)
                    SaveStateStore(_stateStore);
            }
        }
        finally
        {
            EndSuppressWatcher();
        }

        return seededCount;
    }

    public static bool SyncPluginsGuideFile(string? sourceGuideOverride = null)
    {
        try
        {
            var sourcePath = !string.IsNullOrWhiteSpace(sourceGuideOverride)
                ? sourceGuideOverride
                : Path.Combine(AppContext.BaseDirectory, "PLUGINS_AI_GUIDE.md");

            if (!File.Exists(sourcePath))
                return false;

            Directory.CreateDirectory(ZenithPaths.PluginsDir);
            var destPath = Path.Combine(ZenithPaths.PluginsDir, "PLUGINS_AI_GUIDE.md");

            var sourceHash = ComputeStreamSha256(sourcePath);
            if (File.Exists(destPath))
            {
                var existingHash = ComputeStreamSha256(destPath);
                if (string.Equals(sourceHash, existingHash, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            var tempPath = $"{destPath}.{Guid.NewGuid():N}.tmp";
            File.Copy(sourcePath, tempPath, overwrite: true);
            FileRetry.MoveFile(tempPath, destPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[PluginManager] Failed to sync PLUGINS_AI_GUIDE.md: {ex.Message}");
            return false;
        }
    }

    private static string ComputeStreamSha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static PluginsStateStore LoadStateStore()
    {
        var path = ZenithPaths.PluginsStateFilePath;
        if (!File.Exists(path))
            return new PluginsStateStore();

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return new PluginsStateStore();

            var parsed = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.PluginsStateStore);
            if (parsed == null)
                return new PluginsStateStore();

            parsed.Plugins = new Dictionary<string, PluginStateEntry>(
                parsed.Plugins ?? new Dictionary<string, PluginStateEntry>(),
                StringComparer.OrdinalIgnoreCase);
            parsed.SeededBundledPluginIds ??= new List<string>();
            return parsed;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[PluginManager] Failed to parse plugins_state.json ({ex.Message}); resetting state store.");
            return new PluginsStateStore();
        }
    }

    private static void SaveStateStore(PluginsStateStore store)
    {
        var json = JsonSerializer.Serialize(store, LauncherJsonContext.Default.PluginsStateStore);
        AtomicFileWriter.WriteAllText(ZenithPaths.PluginsStateFilePath, json);
    }

    private void UnloadAllInstancesLocked()
    {
        var ids = _loadedInstances.Keys.Union(_scopes.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var id in ids)
            RollbackScopeLocked(id);

        foreach (var instance in _loadedInstances.Values)
        {
            try { instance.Dispose(); } catch { /* ignore dispose failure */ }
        }
        _loadedInstances.Clear();
        _scopes.Clear();
        _slotRegistry.ClearAll();
        DiscordPresenceService.ClearPluginOverride();
    }
}
