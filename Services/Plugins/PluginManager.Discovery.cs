using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

public sealed partial class PluginManager
{
    private Dictionary<string, PluginMetadataProbeResult>? _startupScripts;
    private bool _stateStoreLoadFailed;
    private bool _corruptStateBackedUp;

    // Only called on the new desktop manager before it is handed to the UI thread.
    internal void PrepareStartup()
    {
        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        SyncPluginsGuideFile();
        _startupScripts = new(StringComparer.OrdinalIgnoreCase);
        SeedBundledPlugins();
        foreach (var (path, runtime) in DiscoverPluginFiles(ZenithPaths.PluginsDir))
            if (runtime is JsPluginRuntime && (!_startupScripts.TryGetValue(path, out var cached) ||
                !JsPluginRuntime.MatchesCachedScript(path, cached.Manifest.FileHash)))
                _startupScripts[path] = runtime.ProbeMetadata(path);
    }

    public void ReloadPlugins() => _ = ReloadPluginsAsync();

    public Task ReloadPluginsAsync()
    {
        EnsureHost();
        var scripts = _startupScripts;
        _startupScripts = null;
        if (scripts == null)
        {
            Directory.CreateDirectory(ZenithPaths.PluginsDir);
            SyncPluginsGuideFile();
        }

        // Release any custom Avalonia controls owned by collectible ALCs synchronously on the UI thread
        // before taking _stateLock and unloading ALCs (prevents UI-thread vs _stateLock deadlocks).
        PluginUiDispatch.Invoke(() =>
        {
            foreach (var p in Plugins)
                p.CustomSettingsView = null;
        });

        var retired = RetireAll(out var generation);
        if (!retired.IsCompleted)
        {
            return ResumeReloadAsync(retired, generation, scripts);
        }
        return ActivateReload(generation, scripts);
    }

    private long _reloadGeneration;

    private async Task ResumeReloadAsync(Task retired, long generation, Dictionary<string, PluginMetadataProbeResult>? scripts)
    {
        try
        {
            await retired.ConfigureAwait(false);
            Task activation = Task.CompletedTask;
            PluginUiDispatch.Invoke(() => { activation = ActivateReload(generation, scripts); });
            await activation.ConfigureAwait(false);
        }
        catch (Exception ex) { LauncherLog.Warn($"[Plugins] Deferred reload failed: {ex.Message}"); }
    }

    private Task ActivateReload(long generation, Dictionary<string, PluginMetadataProbeResult>? scripts)
    {
        List<Retirement> failures = [];
        List<Task> cleanupTasks = [];
        try
        {
            lock (_stateLock)
            {
                if (_isDisposed || generation != System.Threading.Volatile.Read(ref _reloadGeneration)) return Task.CompletedTask;
                _stateStore = LoadStateStore(out var previousJson);

                var candidates = DiscoverPluginFiles(ZenithPaths.PluginsDir);
                UpdateTrackedPluginSubdirs(candidates);
                var entries = new List<PluginEntryViewModel>();
                var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seenFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var (filePath, runtime) in candidates)
                {
                    // Revalidate the file at activation. Managed metadata can also depend on sidecars.
                    var probe = runtime is JsPluginRuntime && scripts != null && scripts.TryGetValue(filePath, out var cached)
                        && JsPluginRuntime.MatchesCachedScript(filePath, cached.Manifest.FileHash)
                        ? cached : runtime.ProbeMetadata(filePath);
                    var entry = LoadSinglePluginLocked(filePath, runtime, probe, seenIds, seenFolders, failures, out var activeInstance, out var activeScope);
                    entries.Add(entry);
                    if (activeInstance != null)
                    {
                        _loadedInstances[entry.Id] = activeInstance;
                        if (activeScope != null)
                            _scopes[entry.Id] = activeScope;
                    }
                }

                if (!_stateStoreLoadFailed)
                    SaveStateStore(_stateStore, previousJson);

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
        finally { foreach (var failure in failures) cleanupTasks.Add(FinishRetirementAsync(failure)); }
        return Task.WhenAll(cleanupTasks);
    }

    private PluginEntryViewModel LoadSinglePluginLocked(
        string filePath,
        IPluginRuntime runtime,
        PluginMetadataProbeResult probe,
        HashSet<string> seenIds,
        Dictionary<string, string> seenFolders,
        List<Retirement> failures,
        out IPluginInstance? activeInstance,
        out PluginLifecycleScope? activeScope)
    {
        activeInstance = null;
        activeScope = null;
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

        if (!seenIds.Add(manifest.Id))
        {
            var err = $"Duplicate plugin ID '{manifest.Id}' in '{manifest.FileName}' was ignored.";
            LauncherLog.Warn($"[PluginManager] {err}");
            RecordAudit(manifest.Id, "plugin.load", err, PluginAuditOutcome.Error);
            vm.SetEnabledSilent(false);
            vm.Status = PluginLoadStatus.Error;
            vm.LastError = err;
            return vm;
        }

        var folderKey = PluginHostFsOperations.SanitizePluginFolderName(manifest.Id);
        if (seenFolders.TryGetValue(folderKey, out var existingOwner) &&
            !string.Equals(existingOwner, manifest.Id, StringComparison.OrdinalIgnoreCase))
        {
            var err = $"Plugin ID '{manifest.Id}' collides with folder name of '{existingOwner}'.";
            LauncherLog.Warn($"[PluginManager] {err}");
            RecordAudit(manifest.Id, "plugin.load", err, PluginAuditOutcome.Error);
            vm.SetEnabledSilent(false);
            vm.Status = PluginLoadStatus.Error;
            vm.LastError = err;
            return vm;
        }
        seenFolders[folderKey] = manifest.Id;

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
                RequestedPermissions = new List<string>()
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

        var scope = new PluginLifecycleScope(manifest.Id) { ManagerOwned = true };
        try
        {
            var scopedHost = CreateScopedHost(manifest.Id, manifest.RuntimeKind, scope, currentHash);
            var instance = runtime.Load(filePath, currentHash, scopedHost, RecordPluginRuntimeError);
            activeInstance = instance;
            activeScope = scope;
            if (!string.Equals(instance.Manifest.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Plugin runtime manifest ID '{instance.Manifest.Id}' does not match verified ID '{manifest.Id}'.");
            }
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
            var failure = new Retirement(manifest.Id, scope, activeInstance, scope.CloseAdmission());
            failures.Add(failure);
            _retiring[manifest.Id] = failure;
            activeInstance = null;
            activeScope = null;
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
            var elem = PluginJsonHelper.ToJsonElement(value);
            if (_host is PluginHostBridge or PluginScopedHost)
            {
                PluginHostFsOperations.UpdatePluginConfigKey(pluginId, key, elem);
            }
            else
            {
                var current = _host!.LoadPluginConfig(pluginId);
                current[key] = elem;
                _host.SavePluginConfig(pluginId, current);
            }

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

    private static bool CanInspectEntry(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string[] SafeEntries(string path, string pattern, bool directories)
    {
        try { return directories ? Directory.GetDirectories(path, pattern) : Directory.GetFiles(path, pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"[PluginManager] Cannot enumerate '{path}': {ex.Message}");
            return [];
        }
    }

    private List<(string FilePath, IPluginRuntime Runtime)> DiscoverPluginFiles(string directory)
    {
        var result = new List<(string, IPluginRuntime)>();
        if (!Directory.Exists(directory))
            return result;

        foreach (var file in SafeEntries(directory, "*", false)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!CanInspectEntry(file))
            {
                LauncherLog.Warn($"[PluginManager] Skipping unreadable or reparse point plugin file '{file}'.");
                continue;
            }

            var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(file));
            if (runtime == null)
                continue;

            if (runtime is DotNetPluginRuntime && !DotNetPluginRuntime.IsManagedPluginEntryAssembly(file))
                continue;

            result.Add((file, runtime));
        }

        // Also discover multi-file .NET plugin bundles placed inside direct subfolders (e.g. plugins/<id>/MyPlugin.dll),
        // skipping hidden staging dirs, reparse points, helper dependency DLLs, and plugin data files.
        foreach (var subDir in SafeEntries(directory, "*", true)
                     .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var subName = Path.GetFileName(subDir);
            if (string.IsNullOrEmpty(subName) || subName.StartsWith(".", StringComparison.Ordinal))
                continue;
            if (!CanInspectEntry(subDir))
            {
                LauncherLog.Warn($"[PluginManager] Skipping unreadable or reparse point plugin directory '{subDir}'.");
                continue;
            }

            var sidecarNames = SafeEntries(subDir, "*.plugin.json", false)
                .Select(p => Path.GetFileName(p)[..^".plugin.json".Length])
                .Where(n => !string.IsNullOrEmpty(n))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var file in SafeEntries(subDir, "*.dll", false)
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (!CanInspectEntry(file))
                {
                    LauncherLog.Warn($"[PluginManager] Skipping unreadable or reparse point plugin file '{file}'.");
                    continue;
                }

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

    private PluginsStateStore LoadStateStore() => LoadStateStore(out _);

    private PluginsStateStore LoadStateStore(out string? previousJson)
    {
        previousJson = null;
        var path = ZenithPaths.PluginsStateFilePath;
        if (!File.Exists(path))
        {
            _stateStoreLoadFailed = false;
            return new PluginsStateStore();
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                HandleCorruptStateStore(path, "file is empty");
                return new PluginsStateStore();
            }

            var parsed = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.PluginsStateStore);
            if (parsed == null)
            {
                HandleCorruptStateStore(path, "deserialized to null");
                return new PluginsStateStore();
            }

            parsed.Plugins = new Dictionary<string, PluginStateEntry>(
                parsed.Plugins ?? new Dictionary<string, PluginStateEntry>(),
                StringComparer.OrdinalIgnoreCase);
            parsed.SeededBundledPluginIds ??= new List<string>();
            _stateStoreLoadFailed = false;
            previousJson = json;
            return parsed;
        }
        catch (JsonException ex)
        {
            HandleCorruptStateStore(path, ex.Message);
            return new PluginsStateStore();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _stateStoreLoadFailed = true;
            LauncherLog.Error($"[PluginManager] Failed to read plugins_state.json ({ex.Message}); refusing to overwrite state store.");
            return new PluginsStateStore();
        }
    }

    private void HandleCorruptStateStore(string path, string reason)
    {
        _stateStoreLoadFailed = true;
        if (!_corruptStateBackedUp)
        {
            _corruptStateBackedUp = true;
            try
            {
                var backupPath = $"{path}.{Guid.NewGuid():N}.bak";
                File.Copy(path, backupPath, overwrite: false);
                LauncherLog.Error($"[PluginManager] Corrupt plugins_state.json ({reason}); backed up to '{backupPath}' and refusing to overwrite.");
            }
            catch (Exception backupEx)
            {
                LauncherLog.Error($"[PluginManager] Corrupt plugins_state.json ({reason}); backup failed ({backupEx.Message}); refusing to overwrite.");
            }
        }
        else
        {
            LauncherLog.Error($"[PluginManager] Corrupt plugins_state.json ({reason}); refusing to overwrite.");
        }
    }

    private void SaveStateStore(PluginsStateStore store, string? previousJson = null)
    {
        if (_stateStoreLoadFailed)
        {
            LauncherLog.Warn("[PluginManager] Skipping plugins_state.json write because previous load failed.");
            return;
        }

        var json = JsonSerializer.Serialize(store, LauncherJsonContext.Default.PluginsStateStore);
        if (json == previousJson) return;
        AtomicFileWriter.WriteAllText(ZenithPaths.PluginsStateFilePath, json);
    }

}
