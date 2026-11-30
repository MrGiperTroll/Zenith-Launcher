using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Central coordinator for plugin discovery, trust verification, lifecycle hooks, settings persistence, and UI synchronization.
/// Designed cleanly around <see cref="IPluginRuntime"/> so Stage 2 can add managed .NET (.dll) runtimes without architectural changes.
/// </summary>
public sealed partial class PluginManager : ObservableObject, IDisposable
{
    private readonly IReadOnlyList<IPluginRuntime> _runtimes;
    private readonly object _stateLock = new();
    private readonly Dictionary<string, IPluginInstance> _loadedInstances = new(StringComparer.OrdinalIgnoreCase);

    private IPluginHost? _host;
    private PluginsStateStore _stateStore = new();
    private bool _isDisposed;

    public PluginManager(IReadOnlyList<IPluginRuntime>? runtimes = null)
    {
        _runtimes = runtimes ?? new IPluginRuntime[] { new JsPluginRuntime() };
        ExecuteProfileActionCommand = new RelayCommand<object?>(OnExecuteProfileActionCommand);
    }

    public ObservableCollection<PluginEntryViewModel> Plugins { get; } = new();
    public ObservableCollection<PluginProfileMenuItem> ProfileMenuItems { get; } = new();

    public bool HasPlugins => Plugins.Count > 0;
    public bool HasProfileMenuItems => ProfileMenuItems.Count > 0;
    public int LoadedPluginsCount => _loadedInstances.Count;

    public IRelayCommand<object?> ExecuteProfileActionCommand { get; }

    public Func<PluginTrustRequest, Task<bool>>? TrustConfirmationHandler { get; set; }
    public Func<InstanceModel?>? ResolveFallbackContextInstance { get; set; }

    public void Initialize(IPluginHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        ReloadPlugins();
    }

    public void ReloadPlugins()
    {
        EnsureHost();
        Directory.CreateDirectory(ZenithPaths.PluginsDir);

        lock (_stateLock)
        {
            UnloadAllInstancesLocked();
            _stateStore = LoadStateStore();

            var candidates = DiscoverPluginFiles(ZenithPaths.PluginsDir);
            var entries = new List<PluginEntryViewModel>();

            foreach (var (filePath, runtime) in candidates)
            {
                var entry = LoadSinglePluginLocked(filePath, runtime, out var activeInstance);
                entries.Add(entry);
                if (activeInstance != null)
                {
                    if (_loadedInstances.TryGetValue(entry.Id, out var duplicate))
                    {
                        LauncherLog.Warn($"[PluginManager] Duplicate plugin ID '{entry.Id}'; replacing previous instance.");
                        try { duplicate.Dispose(); } catch { /* ignore */ }
                    }
                    _loadedInstances[entry.Id] = activeInstance;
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
            });
        }
    }

    public async Task<bool> InstallFromFileAsync(string sourceFilePath)
    {
        EnsureHost();
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return false;

        var fullSource = Path.GetFullPath(sourceFilePath);
        var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(fullSource));
        if (runtime == null)
        {
            _host!.ShowToast(L10n.T("plugins_unsupported_file"));
            return false;
        }

        // Probe statically without executing untrusted JS!
        var probe = runtime.ProbeMetadata(fullSource);
        var manifest = probe.Manifest;

        var accepted = await RequestTrustAsync(
            manifest.Id,
            manifest.Name,
            manifest.FileName,
            fullSource,
            manifest.FileHash,
            isFileInstall: true,
            isHashChanged: false);

        if (!accepted)
            return false;

        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        var destPath = Path.Combine(ZenithPaths.PluginsDir, manifest.FileName);
        if (!string.Equals(fullSource, Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(fullSource, destPath, overwrite: true);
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
                AcceptedHash = installedHash
            };
            SaveStateStore(_stateStore);
        }

        ReloadPlugins();
        _host!.ShowToast(string.Format(L10n.T("plugins_installed_toast"), manifest.Name));
        return true;
    }

    public async Task<bool> SetPluginEnabledAsync(string pluginId, bool enabled)
    {
        EnsureHost();
        var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (vm == null)
            return false;

        if (!enabled)
        {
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
                    try { loaded.Dispose(); } catch { /* ignore dispose errors */ }
                }

                menuItems = BuildProfileMenuItemsLocked();
            }

            PluginUiDispatch.Run(() =>
            {
                vm.SetEnabledSilent(false);
                vm.Status = PluginLoadStatus.Disabled;
                vm.LastError = null;
                vm.Settings.Clear();
                vm.RefreshSettingsUiState();
                ApplyProfileMenuItems(menuItems);
                NotifyCollectionSummaries();
            });
            return true;
        }

        // Enabling plugin: verify file still exists & check trust hash.
        if (!File.Exists(vm.SourcePath))
        {
            ReloadPlugins();
            return false;
        }

        var currentHash = JsPluginRuntime.ComputeFileSha256(vm.SourcePath);
        bool needsTrustPrompt;
        bool hashChanged = false;

        lock (_stateLock)
        {
            _stateStore = LoadStateStore();
            if (_stateStore.Plugins.TryGetValue(vm.Id, out var existing) &&
                existing.TrustAccepted &&
                string.Equals(existing.AcceptedHash, currentHash, StringComparison.OrdinalIgnoreCase))
            {
                needsTrustPrompt = false;
            }
            else
            {
                needsTrustPrompt = true;
                hashChanged = existing != null &&
                              !string.IsNullOrEmpty(existing.AcceptedHash) &&
                              !string.Equals(existing.AcceptedHash, currentHash, StringComparison.OrdinalIgnoreCase);
            }
        }

        if (needsTrustPrompt)
        {
            // Keep UI switch visually unchecked until the user explicitly confirms trust.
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
                isFileInstall: false,
                isHashChanged: hashChanged);

            if (!confirmed)
                return false;
        }

        lock (_stateLock)
        {
            _stateStore = LoadStateStore();
            _stateStore.Plugins[vm.Id] = new PluginStateEntry
            {
                Id = vm.Id,
                FileName = vm.FileName,
                Enabled = true,
                TrustAccepted = true,
                AcceptedHash = currentHash
            };
            SaveStateStore(_stateStore);
        }

        ReloadPlugins();
        return true;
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
                sourcePath = vm.SourcePath;

            if (_loadedInstances.Remove(pluginId, out var active))
            {
                try { active.Dispose(); } catch { /* ignore */ }
            }

            _stateStore = LoadStateStore();
            _stateStore.Plugins.Remove(pluginId);
            SaveStateStore(_stateStore);
        }

        if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
        {
            try
            {
                File.Delete(sourcePath);
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"[PluginManager] Failed to delete plugin file '{sourcePath}': {ex.Message}");
            }
        }

        ReloadPlugins();
        if (vm != null)
            _host!.ShowToast(string.Format(L10n.T("plugins_removed_toast"), vm.Name));
    }

    public async Task<BeforeLaunchResult> InvokeBeforeGameLaunchAsync(InstanceModel instance, CancellationToken ct = default)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return BeforeLaunchResult.AllowedEmpty;

        var ctx = new BeforeLaunchContext { Instance = instance };
        foreach (var plugin in active)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await plugin.InvokeBeforeGameLaunchAsync(ctx, ct);
                if (ctx.Cancel)
                    break;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }

        return new BeforeLaunchResult(
            ctx.Cancel,
            ctx.CancelReason,
            ctx.ExtraJvmArgs.AsReadOnly());
    }

    public async Task InvokeGameLaunchedAsync(InstanceModel instance)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        var info = PluginInstanceInfo.FromModel(instance);
        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeGameLaunchedAsync(info);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public async Task InvokeGameExitedAsync(InstanceModel instance, int exitCode)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        var info = PluginInstanceInfo.FromModel(instance);
        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeGameExitedAsync(info, exitCode);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public void InvokeLogReceived(string line)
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
                plugin.InvokeLogReceived(line);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public async Task InvokeInstanceCreatedAsync(InstanceModel instance)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        var info = PluginInstanceInfo.FromModel(instance);
        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeInstanceCreatedAsync(info);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public async Task InvokeInstanceDeletedAsync(string instanceId)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeInstanceDeletedAsync(instanceId);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public void SyncExternalConfigUpdate(string pluginId, string key, JsonElement value)
    {
        PluginUiDispatch.Run(() =>
        {
            var entry = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            var setting = entry?.Settings.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));
            setting?.UpdateFromExternal(value);
        });
    }

    private PluginEntryViewModel LoadSinglePluginLocked(
        string filePath,
        IPluginRuntime runtime,
        out IPluginInstance? activeInstance)
    {
        activeInstance = null;
        var probe = runtime.ProbeMetadata(filePath);
        var manifest = probe.Manifest;
        var currentHash = manifest.FileHash;

        var vm = new PluginEntryViewModel(
            manifest,
            SetPluginEnabledAsync,
            RemovePlugin);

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
                AcceptedHash = string.Empty
            };
            _stateStore.Plugins[manifest.Id] = state;
        }
        else
        {
            state.FileName = manifest.FileName;
        }

        // Security gate: any hash modification invalidates trust and disables execution.
        var hashMatches = state.TrustAccepted &&
                          !string.IsNullOrEmpty(state.AcceptedHash) &&
                          string.Equals(state.AcceptedHash, currentHash, StringComparison.OrdinalIgnoreCase);

        if (!hashMatches)
        {
            state.TrustAccepted = false;
            state.Enabled = false;
            vm.SetEnabledSilent(false);
            vm.NeedsTrust = true;
            vm.Status = PluginLoadStatus.NeedsTrustConfirmation;
            vm.LastError = probe.ParseError;
            return vm;
        }

        vm.NeedsTrust = false;
        if (!state.Enabled)
        {
            vm.SetEnabledSilent(false);
            vm.Status = PluginLoadStatus.Disabled;
            vm.LastError = probe.ParseError;
            return vm;
        }

        vm.SetEnabledSilent(true);

        if (!string.IsNullOrEmpty(probe.ParseError))
        {
            vm.Status = PluginLoadStatus.Error;
            vm.LastError = probe.ParseError;
            return vm;
        }

        try
        {
            var instance = runtime.Load(filePath, currentHash, _host!, RecordPluginRuntimeError);
            activeInstance = instance;
            vm.ApplyManifest(instance.Manifest);
            vm.Status = PluginLoadStatus.Loaded;
            vm.LastError = null;

            PopulateSettingsUi(vm, instance);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[Plugin:{manifest.Id}] Failed to load '{manifest.FileName}': {ex}");
            vm.Status = PluginLoadStatus.Error;
            vm.LastError = ex.Message;
        }

        return vm;
    }

    private void PopulateSettingsUi(PluginEntryViewModel vm, IPluginInstance instance)
    {
        var saved = _host!.LoadPluginConfig(instance.Manifest.Id);
        vm.Settings.Clear();

        foreach (var schema in instance.SettingsSchema)
        {
            JsonElement? initial = saved.TryGetValue(schema.Key, out var existing) ? existing : null;
            var item = new PluginSettingItem(
                schema,
                initial,
                onChanged: (key, val) => OnSettingChangedFromUi(instance, key, val),
                onButton: key => _ = OnSettingButtonFromUiAsync(instance, key));
            vm.Settings.Add(item);
        }

        vm.RefreshSettingsUiState();
    }

    private void OnSettingChangedFromUi(IPluginInstance instance, string key, object? value)
    {
        try
        {
            var current = _host!.LoadPluginConfig(instance.Manifest.Id);
            current[key] = PluginJsonHelper.ToJsonElement(value);
            _host.SavePluginConfig(instance.Manifest.Id, current);
            instance.NotifySettingChanged(key, value);
        }
        catch (Exception ex)
        {
            RecordPluginRuntimeError(instance.Manifest.Id, ex);
        }
    }

    private async Task OnSettingButtonFromUiAsync(IPluginInstance instance, string key)
    {
        try
        {
            await instance.InvokeSettingButtonAsync(key);
        }
        catch (Exception ex)
        {
            RecordPluginRuntimeError(instance.Manifest.Id, ex);
        }
    }

    private List<PluginProfileMenuItem> BuildProfileMenuItemsLocked()
    {
        var list = new List<PluginProfileMenuItem>();
        foreach (var plugin in _loadedInstances.Values)
        {
            foreach (var action in plugin.ProfileActions)
            {
                var capturedAction = action;
                var cmd = new RelayCommand<object?>(param =>
                {
                    var target = param as InstanceModel ?? ResolveFallbackContextInstance?.Invoke();
                    if (target == null)
                        return;

                    _ = ExecutePluginProfileActionAsync(capturedAction, target);
                });

                list.Add(new PluginProfileMenuItem(
                    action.PluginId,
                    action.ActionId,
                    action.Title,
                    cmd));
            }
        }

        return list;
    }

    private void ApplyProfileMenuItems(IReadOnlyList<PluginProfileMenuItem> items)
    {
        ProfileMenuItems.Clear();
        foreach (var item in items)
            ProfileMenuItems.Add(item);
    }

    private void OnExecuteProfileActionCommand(object? parameter)
    {
        // Executed per-item via PluginProfileMenuItem.ExecuteCommand.
    }

    private async Task ExecutePluginProfileActionAsync(PluginProfileActionDefinition action, InstanceModel instance)
    {
        try
        {
            await action.ExecuteAsync(instance);
        }
        catch (Exception ex)
        {
            RecordPluginRuntimeError(action.PluginId, ex);
        }
    }

    private void RecordPluginRuntimeError(string pluginId, Exception ex)
    {
        LauncherLog.Error($"[Plugin:{pluginId}] Runtime error: {ex.Message}");
        PluginUiDispatch.Run(() =>
        {
            var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            if (vm != null)
            {
                vm.LastError = ex.Message;
                if (vm.Status == PluginLoadStatus.Loaded)
                    vm.Status = PluginLoadStatus.Error;
            }
        });
    }

    private async Task<bool> RequestTrustAsync(
        string pluginId,
        string displayName,
        string fileName,
        string sourcePath,
        string fileHash,
        bool isFileInstall,
        bool isHashChanged)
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
            IsFileInstall = isFileInstall,
            IsHashChanged = isHashChanged,
            Completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        return await handler(request);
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
            if (runtime != null)
                result.Add((file, runtime));
        }

        return result;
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
        foreach (var instance in _loadedInstances.Values)
        {
            try { instance.Dispose(); } catch { /* ignore dispose failure */ }
        }
        _loadedInstances.Clear();
    }

    private void NotifyCollectionSummaries()
    {
        OnPropertyChanged(nameof(HasPlugins));
        OnPropertyChanged(nameof(HasProfileMenuItems));
        OnPropertyChanged(nameof(LoadedPluginsCount));
    }

    private void EnsureHost()
    {
        if (_host == null)
            throw new InvalidOperationException("PluginManager must be initialized with an IPluginHost first.");
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        lock (_stateLock)
        {
            UnloadAllInstancesLocked();
        }
        foreach (var runtime in _runtimes)
        {
            try { runtime.Dispose(); } catch { /* ignore */ }
        }
    }
}
