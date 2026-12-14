using System;
using System.Collections.Generic;
using System.Threading;
using ZenithLauncher.Services.Plugins.Ui;
using ZenithLauncher.ViewModels.Dialogs;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Tracks per-plugin resources, hooks, UI patches, theme overrides, and cancellation lifetime,
/// rolling everything back in a deterministic order when the plugin is disabled or unloaded.
/// </summary>
public sealed class PluginLifecycleScope : IDisposable
{
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _token;
    private readonly List<IDisposable> _disposables = new();
    private readonly List<Action> _cleanupActions = new();
    private bool _rolledBack;

    public PluginLifecycleScope(string pluginId)
    {
        PluginId = pluginId ?? throw new ArgumentNullException(nameof(pluginId));
        _token = _cts.Token;
    }

    public string PluginId { get; }

    /// <summary>
    /// Cached token that remains safe to read after the underlying CancellationTokenSource is disposed.
    /// </summary>
    public CancellationToken LifetimeToken => _token;

    internal IDisposable Track(Action remove)
    {
        var handle = new Registration(this, remove);
        RegisterDisposable(handle);
        return handle;
    }

    private sealed class Registration(PluginLifecycleScope scope, Action remove) : IDisposable
    {
        private Action? _remove = remove;

        public void Dispose()
        {
            var action = Interlocked.Exchange(ref _remove, null);
            if (action == null) return;
            scope.UnregisterDisposable(this);
            action();
        }
    }

    public bool IsRolledBack
    {
        get
        {
            lock (_lock)
                return _rolledBack;
        }
    }

    public void RegisterDisposable(IDisposable? disposable)
    {
        if (disposable == null)
            return;

        bool disposeImmediately;
        lock (_lock)
        {
            disposeImmediately = _rolledBack;
            if (!disposeImmediately && !_disposables.Contains(disposable))
                _disposables.Add(disposable);
        }

        if (disposeImmediately)
        {
            try { disposable.Dispose(); }
            catch (Exception ex) { LauncherLog.Warn($"[Plugins] Late disposable cleanup failed for '{PluginId}': {ex.Message}"); }
        }
    }

    public void UnregisterDisposable(IDisposable? disposable)
    {
        if (disposable == null)
            return;

        lock (_lock)
            _disposables.Remove(disposable);
    }

    public void OnRollback(Action? cleanupAction)
    {
        if (cleanupAction == null)
            return;

        bool runImmediately;
        lock (_lock)
        {
            runImmediately = _rolledBack;
            if (!runImmediately)
                _cleanupActions.Add(cleanupAction);
        }

        if (runImmediately)
        {
            try { cleanupAction(); }
            catch (Exception ex) { LauncherLog.Warn($"[Plugins] Late rollback action failed for '{PluginId}': {ex.Message}"); }
        }
    }

    /// <summary>
    /// Deterministically reverts every plugin side effect before instance disposal and ALC unload.
    /// Order: cancel lifetime token -> close modals -> revert visual patches & screen interceptors
    /// -> revert theme brushes/styles/dictionaries -> clear UI slots & presence -> LIFO cleanup actions & disposables.
    /// </summary>
    internal void ExecuteRollback(
        PluginModalCoordinator? modals,
        PluginVisualPatchService? visualPatches,
        PluginThemeAndStyleService? themes,
        PluginUiSlotRegistry? slots)
    {
        List<IDisposable> disposablesSnapshot;
        List<Action> cleanupSnapshot;

        lock (_lock)
        {
            if (_rolledBack)
                return;

            _rolledBack = true;
            disposablesSnapshot = new List<IDisposable>(_disposables);
            cleanupSnapshot = new List<Action>(_cleanupActions);
            _disposables.Clear();
            _cleanupActions.Clear();
        }

        try
        {
            if (!_cts.IsCancellationRequested)
                _cts.Cancel();
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Plugins] Lifetime token cancellation warning for '{PluginId}': {ex.Message}");
        }

        try { modals?.CloseModalsForPlugin(PluginId); }
        catch (Exception ex) { LauncherLog.Warn($"[Plugins] Modal rollback failed for '{PluginId}': {ex.Message}"); }

        try { visualPatches?.RevertPlugin(PluginId); }
        catch (Exception ex) { LauncherLog.Warn($"[Plugins] Visual patch rollback failed for '{PluginId}': {ex.Message}"); }

        try { themes?.RevertPlugin(PluginId); }
        catch (Exception ex) { LauncherLog.Warn($"[Plugins] Theme rollback failed for '{PluginId}': {ex.Message}"); }

        try { slots?.ClearPluginSlots(PluginId); }
        catch (Exception ex) { LauncherLog.Warn($"[Plugins] UI slot rollback failed for '{PluginId}': {ex.Message}"); }

        try { DiscordPresenceService.ClearPluginOverride(PluginId); }
        catch (Exception ex) { LauncherLog.Warn($"[Plugins] Discord override rollback failed for '{PluginId}': {ex.Message}"); }

        for (int i = cleanupSnapshot.Count - 1; i >= 0; i--)
        {
            try { cleanupSnapshot[i](); }
            catch (Exception ex) { LauncherLog.Warn($"[Plugins] Cleanup callback failed for '{PluginId}': {ex.Message}"); }
        }

        for (int i = disposablesSnapshot.Count - 1; i >= 0; i--)
        {
            try { disposablesSnapshot[i].Dispose(); }
            catch (Exception ex) { LauncherLog.Warn($"[Plugins] Disposable rollback failed for '{PluginId}': {ex.Message}"); }
        }

        try { _cts.Dispose(); }
        catch { /* ignore double-dispose */ }
    }

    public void Dispose()
    {
        ExecuteRollback(modals: null, visualPatches: null, themes: null, slots: null);
    }
}
