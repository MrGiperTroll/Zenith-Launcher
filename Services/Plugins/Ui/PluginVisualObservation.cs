using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Ui;

public sealed partial class PluginVisualPatchService
{
    private readonly Dictionary<LauncherScreenId, WeakReference<Control>> _roots = [];
    private readonly ConditionalWeakTable<Control, object> _insertions = new();
    private readonly List<IDisposable> _listeners = [];
    private readonly HashSet<Control> _recycled = [];
    private RegisteredVisualPatch[] _active = [];

    private void ObserveRoot(LauncherScreenId id, Control root)
    {
        if (_roots.TryGetValue(id, out var weak) && weak.TryGetTarget(out var old) && old != root)
            ForgetRoot(id);
        _roots[id] = new(root);
        SyncListeners();
    }

    private void ForgetRoot(LauncherScreenId id)
    {
        if (!_roots.Remove(id, out var weak)) return;
        if (_active.Length != 0 && weak.TryGetTarget(out var root))
            foreach (var node in TraverseSubtree(root).ToArray()) Undo(node);
        SyncListeners();
    }

    private void SyncListeners()
    {
        if (_active.Length == 0 || _roots.Count == 0)
        {
            if (_listeners.Count != 0) StopObserving();
            return;
        }
        if (_listeners.Count != 0) return;
        _listeners.Add(Control.LoadedEvent.AddClassHandler<Control>((node, _) => Realize(node), RoutingStrategies.Direct, true));
        _listeners.Add(Control.UnloadedEvent.AddClassHandler<Control>((node, _) => Undo(node), RoutingStrategies.Direct, true));
        _listeners.Add(StyledElement.DataContextProperty.Changed.AddClassHandler<Control>((node, _) =>
        {
            if (node.IsLoaded) QueueRefresh(node);
        }));
        // Tabs and modal cards can be retained in place while IsVisible changes.
        _listeners.Add(Visual.IsVisibleProperty.Changed.AddClassHandler<Border>((host, _) =>
        {
            if (!host.IsLoaded || PluginSurface.GetTarget(host) == null) return;
            foreach (var node in TraverseSubtree(host)) QueueRefresh(node);
        }));
    }

    private void QueueRefresh(Control node)
    {
        if (_recycled.Add(node) && _recycled.Count == 1)
            Dispatcher.UIThread.Post(RefreshRecycled, DispatcherPriority.Loaded);
    }

    private void StopObserving()
    {
        foreach (var listener in _listeners) listener.Dispose();
        _listeners.Clear();
        _recycled.Clear();
    }

    private void RefreshRecycled()
    {
        var pending = _recycled.ToArray();
        _recycled.Clear();
        foreach (var node in pending)
        {
            Undo(node);
            if (node.IsLoaded) Realize(node);
        }
    }

    private void RefreshVisuals()
    {
        lock (_lock) _active = _visualPatches.Count == 0 ? [] : _visualPatches.OrderBy(p => p.Sequence).ToArray();
        SyncListeners();
        // Undo overlapping edits in reverse registration order, then replay surviving layers.
        foreach (var (node, records) in _appliedByControl.ToArray())
        {
            if (!records.Any(r => !_active.Any(p => p.Sequence == r.PatchSequence))) continue;
            Undo(node);
            if (node.IsLoaded) Realize(node);
        }
        if (_active.Length != 0)
            foreach (var (id, weak) in _roots.ToArray())
                if (weak.TryGetTarget(out var root)) ApplyRules(id, root);
        PatchesChanged?.Invoke();
    }

    private void Undo(Control node)
    {
        if (!_appliedByControl.TryGetValue(node, out var records)) return;
        _appliedByControl.Remove(node);
        for (var i = records.Count - 1; i >= 0; --i) ExecuteRevertActions(records[i].RevertActions);
    }

    // A flyout can live under a separate PopupRoot or the window overlay. Follow its
    // logical Popup back to the placement target before looking for the owning pane.
    private void Realize(Control node)
    {
        if (_active.Length == 0) return;
        Visual? current = node;
        for (int depth = 0; current != null && depth < 256; ++depth)
        {
            foreach (var (id, weak) in _roots)
            {
                if (!weak.TryGetTarget(out var root) || current != root) continue;
                ApplyNode(id, node, _active);
                break;
            }
            current = current switch
            {
                Control { Parent: Popup { PlacementTarget: { } target } } => target,
                Window { Owner: Window owner } => owner,
                _ => current.GetVisualParent()
            };
        }
    }

    private void ApplyNode(LauncherScreenId screen, Control node, IReadOnlyList<RegisteredVisualPatch> patches)
    {
        foreach (var patch in patches)
        {
            if (patch.Descriptor.TargetScreen is { } id && NormalizeScreenId(id) != screen) continue;
            if (_appliedByControl.TryGetValue(node, out var existing) && existing.Any(r => r.PatchSequence == patch.Sequence)) continue;
            if (!MatchesDescriptor(node, patch.Descriptor) || Excluded(node)) continue;
            var context = new VisualPatchContext(screen, node);
            try
            {
                patch.Descriptor.Apply(context);
                foreach (var child in context.InsertedChildren)
                {
                    _insertions.AddOrUpdate(child, this);
                    context.OnRevert(() => _insertions.Remove(child));
                }
                var actions = context.DrainRevertActions();
                if (!_active.Contains(patch)) { ExecuteRevertActions(actions); continue; }
                _appliedByControl.GetOrCreateValue(node).Add(new AppliedPatchRecord
                {
                    PatchSequence = patch.Sequence, PluginId = patch.PluginId, RevertActions = actions.ToList()
                });
            }
            catch (Exception ex)
            {
                ExecuteRevertActions(context.DrainRevertActions());
                LauncherLog.Warn($"[Plugin:{patch.PluginId}] Patch {patch.Descriptor.Id}: {ex.Message}");
            }
        }
    }

    private bool Excluded(Control node)
    {
        Visual? c = node;
        for (int depth = 0; c != null && depth < 256; ++depth)
        {
            if (c is Control control)
            {
                if (string.Equals(control.Name, "PluginTrustModalRoot", StringComparison.Ordinal)) return true;
                if (_insertions.TryGetValue(control, out _)) return true;
            }
            if (c is Border { IsVisible: false } host && PluginSurface.GetTarget(host) != null) return true;
            c = c.GetVisualParent() ?? (c as StyledElement)?.Parent as Visual;
        }
        return false;
    }
}
