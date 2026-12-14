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
        public WeakReference<Control> BaseControl { get; init; } = null!;
        public WeakReference<object?> DataContext { get; init; } = null!;
    }

    private readonly object _lock = new();
    private readonly List<RegisteredInterceptor> _interceptors = new();
    private readonly List<RegisteredVisualPatch> _visualPatches = new();
    private readonly ConditionalWeakTable<Control, List<AppliedPatchRecord>> _appliedByControl = new();
    private readonly List<WeakReference<Control>> _patchedControls = new();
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

        var entry = new RegisteredVisualPatch
        {
            Sequence = Interlocked.Increment(ref _nextSequence),
            PluginId = pluginId,
            Descriptor = descriptor
        };

        lock (_lock)
            _visualPatches.Add(entry);

        NotifyPatchesChangedOnUi();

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
                BaseControl = new WeakReference<Control>(baseControl),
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
    }

    public bool UpdateMountedDataContext(LauncherScreenId screenId, object? dataContext)
    {
        screenId = NormalizeScreenId(screenId);
        MountedScreenSlot? slot;
        lock (_lock)
            _mountedScreens.TryGetValue(screenId, out slot);

        if (slot == null || !slot.BaseControl.TryGetTarget(out var baseControl))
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

        if (!ReferenceEquals(baseControl.DataContext, dataContext))
            baseControl.DataContext = dataContext;

        return true;
    }

    public void ApplyVisualPatchesOnly(LauncherScreenId screenId, Control root)
    {
        ArgumentNullException.ThrowIfNull(root);
        screenId = NormalizeScreenId(screenId);
        List<RegisteredVisualPatch> visualPatches;
        lock (_lock)
        {
            visualPatches = _visualPatches
                .Where(p => p.Descriptor.TargetScreen == null || NormalizeScreenId(p.Descriptor.TargetScreen.Value) == screenId)
                .OrderBy(p => p.Sequence)
                .ToList();
        }

        if (visualPatches.Count > 0)
            ApplyPatchesToTree(screenId, root, visualPatches);
    }

    public void ClearMountedScreens()
    {
        lock (_lock)
            _mountedScreens.Clear();
    }

    /// <summary>
    /// Applies registered screen interceptors and visual patches to the provided base control,
    /// returning the effective root control to mount.
    /// </summary>
    public Control BuildScreenRoot(LauncherScreenId screenId, Control originalControl, object? dataContext)
    {
        ArgumentNullException.ThrowIfNull(originalControl);
        screenId = NormalizeScreenId(screenId);

        DetachFromParent(originalControl);
        RevertAppliedPatchesOnSubtree(originalControl, pluginIdFilter: null);

        List<RegisteredInterceptor> interceptors;
        List<RegisteredVisualPatch> visualPatches;
        lock (_lock)
        {
            interceptors = _interceptors
                .Where(i => NormalizeScreenId(i.Interceptor.TargetScreen) == screenId)
                .OrderBy(i => i.Interceptor.Order)
                .ThenBy(i => i.Sequence)
                .ToList();

            visualPatches = _visualPatches
                .Where(p => p.Descriptor.TargetScreen == null || NormalizeScreenId(p.Descriptor.TargetScreen.Value) == screenId)
                .OrderBy(p => p.Sequence)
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
        if (visualPatches.Count > 0)
            ApplyPatchesToTree(screenId, root, visualPatches);

        return root;
    }

    public void RevertPlugin(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
            return;

        bool hadRegistrations;
        lock (_lock)
        {
            int removedInterceptors = _interceptors.RemoveAll(i => i.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase));
            int removedPatches = _visualPatches.RemoveAll(p => p.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase));
            hadRegistrations = removedInterceptors > 0 || removedPatches > 0;
        }

        PluginUiDispatch.Run(() =>
        {
            RevertAppliedPatchesForPluginOnUi(pluginId);
            if (hadRegistrations)
            {
                RefreshMountedScreensOnUi();
                PatchesChanged?.Invoke();
            }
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
            if (!slot.HostPanel.TryGetTarget(out var hostPanel) ||
                !slot.BaseControl.TryGetTarget(out var baseControl))
            {
                lock (_lock)
                    _mountedScreens.Remove(slot.ScreenId);
                continue;
            }

            slot.DataContext.TryGetTarget(out var dc);
            ApplyMountedSlot(hostPanel, slot.ScreenId, baseControl, dc);
        }
    }

    private void NotifyPatchesChangedOnUi()
    {
        PluginUiDispatch.Run(() =>
        {
            RefreshMountedScreensOnUi();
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

        if (removed)
        {
            PluginUiDispatch.Run(() =>
            {
                RevertAppliedPatchesBySequenceOnUi(entry.Sequence);
                RefreshMountedScreensOnUi();
                PatchesChanged?.Invoke();
            });
        }
    }

    private void ApplyPatchesToTree(LauncherScreenId screenId, Control root, IReadOnlyList<RegisteredVisualPatch> patches)
    {
        foreach (var candidate in TraverseSubtree(root))
        {
            foreach (var patch in patches)
            {
                if (!MatchesDescriptor(candidate, patch.Descriptor))
                    continue;

                var existingRecords = _appliedByControl.GetOrCreateValue(candidate);
                if (existingRecords.Any(r => r.PatchSequence == patch.Sequence))
                    continue;

                var context = new VisualPatchContext(screenId, candidate);
                try
                {
                    patch.Descriptor.Apply(context);
                }
                catch (Exception ex)
                {
                    LauncherLog.Warn($"[Plugins] Visual patch '{patch.Descriptor.Id}' for '{patch.PluginId}' failed: {ex.Message}");
                    ExecuteRevertActions(context.DrainRevertActions());
                    continue;
                }

                var revertActions = context.DrainRevertActions().ToList();
                if (revertActions.Count > 0)
                {
                    existingRecords.Add(new AppliedPatchRecord
                    {
                        PatchSequence = patch.Sequence,
                        PluginId = patch.PluginId,
                        RevertActions = revertActions
                    });

                    TrackPatchedControl(candidate);
                }
            }
        }
    }

    private void TrackPatchedControl(Control control)
    {
        lock (_lock)
        {
            for (int i = _patchedControls.Count - 1; i >= 0; i--)
            {
                if (!_patchedControls[i].TryGetTarget(out var target))
                {
                    _patchedControls.RemoveAt(i);
                }
                else if (ReferenceEquals(target, control))
                {
                    return;
                }
            }

            _patchedControls.Add(new WeakReference<Control>(control));
        }
    }

    private void RevertAppliedPatchesOnSubtree(Control root, string? pluginIdFilter)
    {
        foreach (var control in TraverseSubtree(root))
        {
            if (!_appliedByControl.TryGetValue(control, out var records) || records.Count == 0)
                continue;

            for (int i = records.Count - 1; i >= 0; i--)
            {
                if (pluginIdFilter == null || records[i].PluginId.Equals(pluginIdFilter, StringComparison.OrdinalIgnoreCase))
                {
                    ExecuteRevertActions(records[i].RevertActions);
                    records.RemoveAt(i);
                }
            }
        }
    }

    private void RevertAppliedPatchesForPluginOnUi(string pluginId)
    {
        List<Control> liveControls = DrainLivePatchedControls();
        foreach (var control in liveControls)
        {
            if (!_appliedByControl.TryGetValue(control, out var records) || records.Count == 0)
                continue;

            for (int i = records.Count - 1; i >= 0; i--)
            {
                if (records[i].PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase))
                {
                    ExecuteRevertActions(records[i].RevertActions);
                    records.RemoveAt(i);
                }
            }
        }
    }

    private void RevertAppliedPatchesBySequenceOnUi(long patchSequence)
    {
        List<Control> liveControls = DrainLivePatchedControls();
        foreach (var control in liveControls)
        {
            if (!_appliedByControl.TryGetValue(control, out var records) || records.Count == 0)
                continue;

            for (int i = records.Count - 1; i >= 0; i--)
            {
                if (records[i].PatchSequence == patchSequence)
                {
                    ExecuteRevertActions(records[i].RevertActions);
                    records.RemoveAt(i);
                }
            }
        }
    }

    private List<Control> DrainLivePatchedControls()
    {
        var live = new List<Control>();
        lock (_lock)
        {
            for (int i = _patchedControls.Count - 1; i >= 0; i--)
            {
                if (_patchedControls[i].TryGetTarget(out var target))
                    live.Add(target);
                else
                    _patchedControls.RemoveAt(i);
            }
        }
        return live;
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
