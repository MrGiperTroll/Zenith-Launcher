using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Central coordinator for plugin discovery (.js and .dll), capability &amp; trust verification,
/// runtime audit log, lifecycle hooks, settings persistence, and UI synchronization.
/// </summary>
public sealed partial class PluginManager : ObservableObject, IDisposable
{
    private readonly IReadOnlyList<IPluginRuntime> _runtimes;
    private readonly PluginUiSlotRegistry _slotRegistry;
    private readonly object _stateLock = new();
    private readonly object _auditLock = new();
    private readonly Dictionary<string, IPluginInstance> _loadedInstances = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PluginLifecycleScope> _scopes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<PluginAuditEntry>> _auditLogs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _launchTimestamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _pendingBundledUpgradeIds = new();

    private IPluginHost? _host;
    private PluginsStateStore _stateStore = new();
    private bool _eventsHooked;
    private volatile bool _isDisposed;
    internal bool IsDisposed => _isDisposed;
    private readonly PluginLogDelivery _delivery;
    public long DroppedLogLines => _delivery.Dropped;

    public PluginManager(IReadOnlyList<IPluginRuntime>? runtimes = null)
    {
        _delivery = new PluginLogDelivery(DeliverLog);
        _runtimes = runtimes ?? new IPluginRuntime[]
        {
            new JsPluginRuntime(),
            new DotNetPluginRuntime()
        };
        _slotRegistry = new PluginUiSlotRegistry(RecordPluginRuntimeError);
        _slotRegistry.SlotsChanged += OnSlotRegistryChanged;
        ExecuteProfileActionCommand = new RelayCommand<object?>(OnExecuteProfileActionCommand);
    }

    public ObservableCollection<PluginEntryViewModel> Plugins { get; } = new();
    public ObservableCollection<PluginProfileMenuItem> ProfileMenuItems { get; } = new();
    public ObservableCollection<PluginSidebarPageItem> SidebarPages => _slotRegistry.SidebarPages;
    public ObservableCollection<PluginHomeWidgetItem> TopHomeWidgets => _slotRegistry.TopHomeWidgets;
    public ObservableCollection<PluginHomeWidgetItem> BottomHomeWidgets => _slotRegistry.BottomHomeWidgets;
    public ObservableCollection<PluginOverlayItem> Overlays => _slotRegistry.Overlays;
    public ObservableCollection<PluginOverlayItem> WorkspaceOverlays => _slotRegistry.WorkspaceOverlays;

    public bool HasPlugins => Plugins.Count > 0;
    public bool HasProfileMenuItems => ProfileMenuItems.Count > 0;
    public bool HasSidebarPages => SidebarPages.Count > 0;
    public bool HasTopHomeWidgets => TopHomeWidgets.Count > 0;
    public bool HasBottomHomeWidgets => BottomHomeWidgets.Count > 0;
    public bool HasOverlays => Overlays.Count > 0;
    public bool HasWorkspaceOverlays => WorkspaceOverlays.Count > 0;
    public int LoadedPluginsCount => _loadedInstances.Count;

    public IRelayCommand<object?> ExecuteProfileActionCommand { get; }

    public Func<PluginTrustRequest, Task<bool>>? TrustConfirmationHandler { get; set; }
    public Func<InstanceModel?>? ResolveFallbackContextInstance { get; set; }
    public event Action? PluginFilterStateInvalidated;
    public event Action? UiSlotsChanged;

    public void Initialize(IPluginHost host, bool seedBundledPlugins = false)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        if (host is PluginHostBridge bridge)
            bridge.AttachSlotRegistry(_slotRegistry);

        if (!_eventsHooked)
        {
            _eventsHooked = true;
            ZenithTheme.ThemeApplied += OnHostThemeApplied;
            L10n.LanguageChanged += OnHostLanguageChanged;
        }

        if (seedBundledPlugins)
            SeedBundledPlugins();
        DotNetPluginRuntime.CleanupStaleNativeShadowDirs();
        ReloadPlugins();
        StartPluginsWatcher();
    }

    public IReadOnlyList<PluginInstanceTabItem> GetInstanceTabs() =>
        _slotRegistry.BuildInstanceTabs();

    public IReadOnlyList<PluginInstanceActionItem> GetInstanceActions(
        InstanceModel instance,
        InstanceActionPlacement placement) =>
        _slotRegistry.BuildInstanceActions(PluginInstanceMapper.FromModel(instance), placement);

    private void OnSlotRegistryChanged()
    {
        NotifySlotCollections();
        UiSlotsChanged?.Invoke();
    }

    private void NotifySlotCollections()
    {
        OnPropertyChanged(nameof(HasSidebarPages));
        OnPropertyChanged(nameof(HasTopHomeWidgets));
        OnPropertyChanged(nameof(HasBottomHomeWidgets));
        OnPropertyChanged(nameof(HasOverlays));
        OnPropertyChanged(nameof(HasWorkspaceOverlays));
    }

    private void OnHostThemeApplied(string accentHex)
        => _ = InvokeThemeChangedAsync(accentHex);

    private void OnHostLanguageChanged()
    {
        PluginUiDispatch.Run(() =>
        {
            foreach (var entry in Plugins)
                entry.RefreshSettingsUiState();
        });
        _ = InvokeLanguageChangedAsync(L10n.CurrentLanguage);
    }

    public IReadOnlyList<PluginAuditEntry> GetAuditLog(string pluginId)
    {
        lock (_auditLock)
        {
            return _auditLogs.TryGetValue(pluginId, out var list)
                ? list.ToList()
                : Array.Empty<PluginAuditEntry>();
        }
    }

    public void ClearAuditLog(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
            return;

        lock (_auditLock)
        {
            _auditLogs.Remove(pluginId);
        }

        PluginUiDispatch.Run(() =>
        {
            var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            vm?.SyncAuditEntries(Array.Empty<PluginAuditEntry>());
        });
    }

    public bool IsPermissionGranted(string pluginId, string permission)
    {
        if (string.IsNullOrWhiteSpace(pluginId) || string.IsNullOrWhiteSpace(permission))
            return false;

        lock (_stateLock)
        {
            if (!_stateStore.Plugins.TryGetValue(pluginId, out var state))
                return false;

            if (!state.TrustAccepted || !state.Enabled)
                return false;

            return state.GrantedPermissions.Any(p =>
                string.Equals(p, permission, StringComparison.OrdinalIgnoreCase));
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

    private void RecordAudit(string pluginId, string action, string detail, PluginAuditOutcome outcome)
    {
        var entry = new PluginAuditEntry(DateTime.UtcNow, action, detail, outcome);
        lock (_auditLock)
        {
            if (!_auditLogs.TryGetValue(pluginId, out var list))
            {
                list = new List<PluginAuditEntry>();
                _auditLogs[pluginId] = list;
            }

            list.Add(entry);
            while (list.Count > PluginEntryViewModel.MaxAuditEntries)
                list.RemoveAt(0);
        }

        if (outcome is PluginAuditOutcome.Denied or PluginAuditOutcome.Filtered or PluginAuditOutcome.Error)
            LauncherLog.Warn($"[Plugin:{pluginId}] Audit {outcome} [{action}]: {detail}");
        else
            LauncherLog.Info($"[Plugin:{pluginId}] Audit [{action}]: {detail}");

        PluginUiDispatch.Run(() =>
        {
            var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            vm?.AppendAuditEntry(entry);
        });
    }

    private IPluginHost CreateScopedHost(string pluginId, PluginRuntimeKind runtimeKind, PluginLifecycleScope? scope = null, string? fileHash = null)
    {
        if (_host is PluginHostBridge bridge)
        {
            return new PluginScopedHost(
                pluginId,
                bridge,
                (pid, perm) => runtimeKind == PluginRuntimeKind.ManagedDll || IsPermissionGranted(pid, perm),
                RecordAudit,
                _slotRegistry,
                isFullTrust: runtimeKind == PluginRuntimeKind.ManagedDll,
                scope: scope,
                isBuiltInAiFullTrust: IsAuthenticBundledCrashDoctorHash(pluginId, runtimeKind, fileHash));
        }
        return _host!;
    }

    internal void AttachAiCrashDoctorService(AiCrashDoctorService? service) =>
        (_host as PluginHostBridge)?.AttachAiCrashDoctorService(service);

    private sealed record Retirement(string Id, PluginLifecycleScope? Scope, IPluginInstance? Instance, Task Drain)
    {
        internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Dictionary<string, Retirement> _retiring = new(StringComparer.OrdinalIgnoreCase);

    private Retirement? DetachLocked(string id)
    {
        _scopes.Remove(id, out var scope);
        _loadedInstances.Remove(id, out var instance);
        if (scope == null && instance == null) return null;
        return _retiring[id] = new(id, scope, instance, scope?.CloseAdmission() ?? Task.CompletedTask);
    }

    private async Task FinishRetirementAsync(Retirement item)
    {
        try
        {
            if (item.Scope != null) await item.Scope.CancelLifetimeAsync().ConfigureAwait(false);
            await item.Drain.ConfigureAwait(false);
            PluginUiDispatch.Invoke(() =>
            {
                var bridge = _host as PluginHostBridge;
                try { item.Scope?.ExecuteRollback(bridge?.ModalCoordinator, bridge?.VisualPatchService, bridge?.ThemeService, _slotRegistry); }
                finally
                {
                    if (item.Scope is { } scope)
                    {
                        var cleanup = scope.FailedLoadCleanup;
                        scope.FailedLoadCleanup = null;
                        cleanup?.Invoke();
                    }
                    item.Instance?.Dispose();
                }
            });
            if (item.Instance is DotNetPluginRuntime.DotNetPluginInstance managed)
                await managed.DisposalCompleted.ConfigureAwait(false);
        }
        catch (Exception ex) { LauncherLog.Warn($"[Plugins] Retirement failed for '{item.Id}': {ex.Message}"); }
        finally
        {
            lock (_stateLock) _retiring.Remove(item.Id);
            item.Finished.TrySetResult();
        }
    }

    private Task RetireAll(out long generation)
    {
        Retirement[] starting;
        Task[] pending;
        lock (_stateLock)
        {
            generation = ++_reloadGeneration;
            starting = _loadedInstances.Keys.Union(_scopes.Keys, StringComparer.OrdinalIgnoreCase).ToArray()
                .Select(DetachLocked).OfType<Retirement>().ToArray();
            pending = _retiring.Values.Select(r => r.Finished.Task).ToArray();
        }
        foreach (var item in starting) _ = FinishRetirementAsync(item);
        return Task.WhenAll(pending);
    }

    private List<PluginProfileMenuItem> BuildProfileMenuItemsLocked()
    {
        var list = new List<PluginProfileMenuItem>();
        foreach (var plugin in _loadedInstances.Values)
        {
            foreach (var action in plugin.ProfileActions)
            {
                var capturedAction = action;
                _scopes.TryGetValue(plugin.Manifest.Id, out var owner);
                var cmd = new RelayCommand<object?>(param =>
                {
                    var target = param as InstanceModel ?? ResolveFallbackContextInstance?.Invoke();
                    if (target == null)
                        return;

                    _ = ExecutePluginProfileActionAsync(capturedAction, target, owner);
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

    private async Task ExecutePluginProfileActionAsync(PluginProfileActionDefinition action, InstanceModel instance, PluginLifecycleScope? owner)
    {
        using var lease = owner?.TryEnter();
        if (owner != null && lease == null) return;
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
        RecordAudit(pluginId, "runtime.error", ex.Message, PluginAuditOutcome.Error);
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

    private void NotifyCollectionSummaries()
    {
        OnPropertyChanged(nameof(HasPlugins));
        OnPropertyChanged(nameof(HasProfileMenuItems));
        OnPropertyChanged(nameof(LoadedPluginsCount));
        NotifySlotCollections();
    }

    private void EnsureHost()
    {
        if (_host == null)
            throw new InvalidOperationException("PluginManager must be initialized with an IPluginHost first.");
    }

    internal WeakReference? GetLoadedLoadContextWeakRefForTests(string pluginId)
    {
        lock (_stateLock)
        {
            if (_loadedInstances.TryGetValue(pluginId, out var instance) &&
                instance is DotNetPluginRuntime.DotNetPluginInstance dotNet)
            {
                return dotNet.LoadContextWeakRef;
            }
            return null;
        }
    }

    internal WeakReference? GetJsInstanceWeakRefForTests(string id)
    {
        lock (_stateLock)
            return _loadedInstances.TryGetValue(id, out var instance) && instance is Js.JsPluginInstance
                ? new WeakReference(instance) : null;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _delivery.Dispose();
        _launchTimestamps.Clear();
        StopPluginsWatcher();
        if (_eventsHooked)
        {
            _eventsHooked = false;
            ZenithTheme.ThemeApplied -= OnHostThemeApplied;
            L10n.LanguageChanged -= OnHostLanguageChanged;
        }
        _slotRegistry.SlotsChanged -= OnSlotRegistryChanged;
        try
        {
            PluginUiDispatch.Run(() =>
            {
                foreach (var p in Plugins)
                    p.CustomSettingsView = null;
                Plugins.Clear();
                ProfileMenuItems.Clear();
            });
        }
        catch
        {
            // Ignore UI dispatch errors during app shutdown
        }
        _ = FinishShutdownAsync(RetireAll(out _));
    }

    private async Task FinishShutdownAsync(Task retired)
    {
        await retired.ConfigureAwait(false);
        PluginUiDispatch.Invoke(FinishShutdown);
    }

    private void FinishShutdown()
    {
        if (_host is PluginHostBridge ownedBridge)
            ownedBridge.DisposeOwnedV2Services();

        foreach (var runtime in _runtimes)
        {
            try { runtime.Dispose(); } catch { /* ignore */ }
        }
    }
}
