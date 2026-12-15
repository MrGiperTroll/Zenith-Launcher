using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Ui;

/// <summary>
/// Manages plugin screen interceptors and declarative visual tree patches across launcher panes,
/// tracking every mutation with undo records for deterministic rollback on plugin disable/unload.
/// </summary>
public sealed partial class PluginVisualPatchService
{
    private sealed class RegisteredInterceptor
    {
        public long Sequence { get; init; }
        public string PluginId { get; init; } = string.Empty;
        public IScreenInterceptor Interceptor { get; init; } = null!;
    }

    private sealed class RegisteredVisualPatch
    {
        public long Sequence { get; init; }
        public string PluginId { get; init; } = string.Empty;
        public VisualPatchDescriptor Descriptor { get; init; } = null!;
    }

    private sealed class AppliedPatchRecord
    {
        public long PatchSequence { get; init; }
        public string PluginId { get; init; } = string.Empty;
        public List<Action> RevertActions { get; init; } = new();
    }

    private sealed class MountedScreenSlot
    {
        public LauncherScreenId ScreenId { get; init; }
        public WeakReference<Panel> HostPanel { get; init; } = null!;
        // ReplaceContent detaches the original. Own it until unmount so rollback survives GC.
        public Control BaseControl { get; init; } = null!;
        public WeakReference<object?> DataContext { get; init; } = null!;
    }

    private readonly object _lock = new();
    private readonly List<RegisteredInterceptor> _interceptors = new();
    private readonly List<RegisteredVisualPatch> _visualPatches = new();
    private readonly ConditionalWeakTable<Control, List<AppliedPatchRecord>> _appliedByControl = new();
    private readonly Dictionary<LauncherScreenId, MountedScreenSlot> _mountedScreens = new();
    private long _nextSequence;

    public event Action? PatchesChanged;

    public IPluginUiPatchService CreateScopedService(string pluginId, PluginLifecycleScope? scope = null)
    {
        return new ScopedPluginUiPatchService(pluginId, this, scope);
    }

    public IDisposable RegisterScreenInterceptor(string pluginId, IScreenInterceptor interceptor, PluginLifecycleScope? scope = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(interceptor);
        scope?.LifetimeToken.ThrowIfCancellationRequested();

        var entry = new RegisteredInterceptor
        {
            Sequence = Interlocked.Increment(ref _nextSequence),
            PluginId = pluginId,
            Interceptor = interceptor
        };

        lock (_lock)
            _interceptors.Add(entry);

        NotifyPatchesChangedOnUi();

        var handle = new PatchRegistrationHandle(() => RemoveInterceptor(entry), scope);
        scope?.RegisterDisposable(handle);
        return handle;
    }

    public IDisposable RegisterVisualPatch(string pluginId, VisualPatchDescriptor descriptor, PluginLifecycleScope? scope = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(descriptor);
        scope?.LifetimeToken.ThrowIfCancellationRequested();

        var entry = new RegisteredVisualPatch
        {
            Sequence = Interlocked.Increment(ref _nextSequence),
            PluginId = pluginId,
            Descriptor = descriptor
        };

        lock (_lock)
            _visualPatches.Add(entry);

        PluginUiDispatch.Run(RefreshVisuals);

        var handle = new PatchRegistrationHandle(() => RemoveVisualPatch(entry), scope);
        scope?.RegisterDisposable(handle);
        return handle;
    }

    /// <summary>
    /// Mounts a screen base control inside a dedicated host Panel while applying active screen interceptors
    /// and visual patches. Re-calling on updates cleanly detaches the base control from prior wrappers.
    /// </summary>
    private static LauncherScreenId NormalizeScreenId(LauncherScreenId screenId)
    {
#pragma warning disable CS0618
        return screenId == LauncherScreenId.ContentBrowser ? LauncherScreenId.Modpacks : screenId;
#pragma warning restore CS0618
    }

    public void MountScreen(Panel hostPanel, LauncherScreenId screenId, Control baseControl, object? dataContext)
    {
        ArgumentNullException.ThrowIfNull(hostPanel);
        ArgumentNullException.ThrowIfNull(baseControl);
        screenId = NormalizeScreenId(screenId);

        lock (_lock)
        {
            _mountedScreens[screenId] = new MountedScreenSlot
            {
                ScreenId = screenId,
                HostPanel = new WeakReference<Panel>(hostPanel),
                BaseControl = baseControl,
                DataContext = new WeakReference<object?>(dataContext)
            };
        }

        ApplyMountedSlot(hostPanel, screenId, baseControl, dataContext);
    }

    public void UnmountScreen(LauncherScreenId screenId)
    {
        screenId = NormalizeScreenId(screenId);
        lock (_lock)
            _mountedScreens.Remove(screenId);
        ForgetRoot(screenId);
    }

    public bool UpdateMountedDataContext(LauncherScreenId screenId, object? dataContext)
    {
        screenId = NormalizeScreenId(screenId);
        MountedScreenSlot? slot;
        lock (_lock)
            _mountedScreens.TryGetValue(screenId, out slot);

        if (slot == null)
            return false;

        lock (_lock)
        {
            _mountedScreens[screenId] = new MountedScreenSlot
            {
                ScreenId = slot.ScreenId,
                HostPanel = slot.HostPanel,
                BaseControl = slot.BaseControl,
                DataContext = new WeakReference<object?>(dataContext)
            };
        }

        if (!ReferenceEquals(slot.BaseControl.DataContext, dataContext))
            slot.BaseControl.DataContext = dataContext;

        return true;
    }

    public void ApplyVisualPatchesOnly(LauncherScreenId screenId, Control root)
    {
        ArgumentNullException.ThrowIfNull(root);
        screenId = NormalizeScreenId(screenId);
        ObserveRoot(screenId, root);
        ApplyRules(screenId, root);
    }

    public void ClearMountedScreens()
    {
        lock (_lock)
            _mountedScreens.Clear();
        _roots.Clear();
        StopObserving();
        foreach (var pair in _appliedByControl.ToArray()) Undo(pair.Key);
    }

    /// <summary>
    /// Applies registered screen interceptors and visual patches to the provided base control,
    /// returning the effective root control to mount.
    /// </summary>
    public Control BuildScreenRoot(LauncherScreenId screenId, Control originalControl, object? dataContext)
    {
        ArgumentNullException.ThrowIfNull(originalControl);
        screenId = NormalizeScreenId(screenId);

        ForgetRoot(screenId);
        DetachFromParent(originalControl);

        List<RegisteredInterceptor> interceptors;
        lock (_lock)
        {
            interceptors = _interceptors.Count == 0 ? [] : _interceptors
                .Where(i => NormalizeScreenId(i.Interceptor.TargetScreen) == screenId)
                .OrderBy(i => i.Interceptor.Order)
                .ThenBy(i => i.Sequence)
                .ToList();
        }

        var ctx = new ScreenPatchContext(screenId, originalControl, dataContext, DetachWrapperChild);
        foreach (var item in interceptors)
        {
            try
            {
                item.Interceptor.Intercept(ctx);
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[Plugins] Screen interceptor for '{item.PluginId}' failed on {screenId}: {ex.Message}");
            }
        }

        var root = ctx.CurrentControl;
        ApplyVisualPatchesOnly(screenId, root);

        return root;
    }

    public void RevertPlugin(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
            return;

        bool rebuild;
        lock (_lock)
        {
            int removedInterceptors = _interceptors.RemoveAll(i => i.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase));
            int removedRules = _visualPatches.RemoveAll(p => p.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase));
            if (removedRules == 0 && removedInterceptors == 0) return;
            rebuild = removedInterceptors > 0;
        }

        PluginUiDispatch.Run(() =>
        {
            if (rebuild) RefreshMountedScreensOnUi();
            RefreshVisuals();
        });
    }

    public static void DetachFromParent(Control control)
    {
        if (control.Parent == null)
            return;

        switch (control.Parent)
        {
            case Panel panel:
                panel.Children.Remove(control);
                break;
            case Decorator decorator when ReferenceEquals(decorator.Child, control):
                decorator.Child = null;
                break;
            case ContentControl contentControl when ReferenceEquals(contentControl.Content, control):
                contentControl.Content = null;
                break;
            case ContentPresenter presenter when ReferenceEquals(presenter.Content, control):
                presenter.Content = null;
                break;
        }
    }

    private void ApplyMountedSlot(Panel hostPanel, LauncherScreenId screenId, Control baseControl, object? dataContext)
    {
        // Static XAML children are already in place. Keep their bindings and attachment intact.
        if (!_roots.ContainsKey(screenId) && hostPanel.Children.Count == 1 && hostPanel.Children[0] == baseControl)
        {
            bool intercepted;
            lock (_lock) intercepted = _interceptors.Exists(i => NormalizeScreenId(i.Interceptor.TargetScreen) == screenId);
            if (!intercepted)
            {
                ApplyVisualPatchesOnly(screenId, baseControl);
                return;
            }
        }
        hostPanel.Children.Clear();
        var effectiveRoot = BuildScreenRoot(screenId, baseControl, dataContext);
        DetachFromParent(effectiveRoot);
        hostPanel.Children.Add(effectiveRoot);
    }

    private void RefreshMountedScreensOnUi()
    {
        List<MountedScreenSlot> slots;
        lock (_lock)
            slots = _mountedScreens.Values.ToList();

        foreach (var slot in slots)
        {
            if (!slot.HostPanel.TryGetTarget(out var hostPanel))
            {
                lock (_lock)
                    _mountedScreens.Remove(slot.ScreenId);
                continue;
            }

            slot.DataContext.TryGetTarget(out var dc);
            ApplyMountedSlot(hostPanel, slot.ScreenId, slot.BaseControl, dc);
        }
    }

    private void NotifyPatchesChangedOnUi()
    {
        PluginUiDispatch.Run(() =>
        {
            RefreshMountedScreensOnUi();
            if (_active.Length != 0 && _roots.TryGetValue(LauncherScreenId.MainWindow, out var weak) && weak.TryGetTarget(out var window))
                ApplyRules(LauncherScreenId.MainWindow, window);
            PatchesChanged?.Invoke();
        });
    }

    private void RemoveInterceptor(RegisteredInterceptor entry)
    {
        bool removed;
        lock (_lock)
            removed = _interceptors.Remove(entry);

        if (removed)
            NotifyPatchesChangedOnUi();
    }

    private void RemoveVisualPatch(RegisteredVisualPatch entry)
    {
        bool removed;
        lock (_lock)
            removed = _visualPatches.Remove(entry);

        if (removed) PluginUiDispatch.Run(RefreshVisuals);
    }

    private void ApplyRules(LauncherScreenId screenId, Control root)
    {
        var patches = _active;
        if (patches.Length == 0 || !Array.Exists(patches, p => p.Descriptor.TargetScreen is not { } id || NormalizeScreenId(id) == screenId))
            return;
        foreach (var candidate in TraverseSubtree(root).ToArray())
            ApplyNode(screenId, candidate, patches);
    }

    private static void ExecuteRevertActions(IReadOnlyList<Action> actions)
    {
        for (int i = actions.Count - 1; i >= 0; i--)
        {
            try { actions[i](); }
            catch (Exception ex) { LauncherLog.Warn($"[Plugins] Visual patch revert action failed: {ex.Message}"); }
        }
    }

    private static bool MatchesDescriptor(Control control, VisualPatchDescriptor descriptor)
    {
        if (!string.IsNullOrEmpty(descriptor.ElementName) &&
            !string.Equals(control.Name, descriptor.ElementName, StringComparison.Ordinal))
        {
            return false;
        }

        if (descriptor.TargetType != null && !descriptor.TargetType.IsInstanceOfType(control))
            return false;

        if (descriptor.Predicate != null)
        {
            try
            {
                if (!descriptor.Predicate(control))
                    return false;
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    private static Control DetachWrapperChild(Control wrapper) => wrapper;

    private static IEnumerable<Control> TraverseSubtree(Control root)
    {
        var visited = new HashSet<Control>();
        var queue = new Queue<Control>();
        if (visited.Add(root))
            queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            yield return current;

            foreach (var logicalChild in current.GetLogicalChildren())
            {
                if (logicalChild is Control lc && visited.Add(lc))
                    queue.Enqueue(lc);
            }

            foreach (var visualChild in current.GetVisualChildren())
            {
                if (visualChild is Control vc && visited.Add(vc))
                    queue.Enqueue(vc);
            }
        }
    }
}
