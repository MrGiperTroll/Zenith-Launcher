using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

public sealed partial class PluginSidebarPageItem : ObservableObject
{
    public const string DefaultExtensionIconSvg =
        "M20.5 11H19V7c0-1.1-.9-2-2-2h-4V3.5C13 2.12 11.88 1 10.5 1S8 2.12 8 3.5V5H4c-1.1 0-1.99.9-1.99 2v3.8H3.5c1.49 0 2.7 1.21 2.7 2.7s-1.21 2.7-2.7 2.7H2V20c0 1.1.9 2 2 2h3.8v-1.5c0-1.49 1.21-2.7 2.7-2.7 1.49 0 2.7 1.21 2.7 2.7V22H17c1.1 0 2-.9 2-2v-4h1.5c1.38 0 2.5-1.12 2.5-2.5S21.88 11 20.5 11z";

    public PluginSidebarPageItem(
        string pluginId,
        string slotId,
        string title,
        int order,
        string? iconSvgData,
        Func<Control?> factory)
    {
        PluginId = pluginId;
        SlotId = slotId;
        FullId = $"{pluginId}:{slotId}";
        _title = string.IsNullOrWhiteSpace(title) ? slotId : title.Trim();
        Order = order;
        IconGeometry = ParseSvgGeometrySafe(iconSvgData, DefaultExtensionIconSvg);
        Factory = factory;
    }

    public string PluginId { get; }
    public string SlotId { get; }
    public string FullId { get; }
    [ObservableProperty] private string _title = string.Empty;
    public int Order { get; }
    public Geometry IconGeometry { get; }
    public Func<Control?> Factory { get; private set; }

    [ObservableProperty] private bool _isActive;
    private Control? _cachedContent;

    public Control? ResolveContent(Action<string, Exception> onError)
    {
        if (_cachedContent != null)
            return _cachedContent;

        try
        {
            _cachedContent = Factory();
        }
        catch (Exception ex)
        {
            onError(PluginId, ex);
        }

        return _cachedContent;
    }

    public void ClearCachedContent() => _cachedContent = null;

    internal void Release()
    {
        ClearCachedContent();
        Factory = static () => null;
    }

    internal static Geometry ParseSvgGeometrySafe(string? svgData, string fallbackSvg)
    {
        if (!string.IsNullOrWhiteSpace(svgData))
        {
            try
            {
                return Geometry.Parse(svgData.Trim());
            }
            catch
            {
                // Fall back to clean default extension icon
            }
        }

        return Geometry.Parse(fallbackSvg);
    }
}

public sealed partial class PluginHomeWidgetItem : ObservableObject
{
    public PluginHomeWidgetItem(
        string pluginId,
        string slotId,
        string title,
        HomeWidgetPlacement placement,
        int order,
        Control content)
    {
        PluginId = pluginId;
        SlotId = slotId;
        FullId = $"{pluginId}:{slotId}";
        _title = title;
        Placement = placement;
        Order = order;
        Content = content;
    }

    public string PluginId { get; }
    public string SlotId { get; }
    public string FullId { get; }
    [ObservableProperty] private string _title = string.Empty;
    public HomeWidgetPlacement Placement { get; }
    public int Order { get; }
    public Control Content { get; }
}

public sealed partial class PluginInstanceTabItem : ObservableObject
{
    public PluginInstanceTabItem(
        string pluginId,
        string slotId,
        string title,
        int order,
        string? iconSvgData,
        Func<PluginInstanceInfo, Control?> factory)
    {
        PluginId = pluginId;
        SlotId = slotId;
        FullId = $"{pluginId}:{slotId}";
        _title = string.IsNullOrWhiteSpace(title) ? slotId : title.Trim();
        Order = order;
        IconGeometry = PluginSidebarPageItem.ParseSvgGeometrySafe(iconSvgData, PluginSidebarPageItem.DefaultExtensionIconSvg);
        Factory = factory;
    }

    public string PluginId { get; }
    public string SlotId { get; }
    public string FullId { get; }
    [ObservableProperty] private string _title = string.Empty;
    public int Order { get; }
    public Geometry IconGeometry { get; }
    public Func<PluginInstanceInfo, Control?> Factory { get; }

    [ObservableProperty] private bool _isActive;
}

public sealed partial class PluginInstanceActionItem : ObservableObject
{
    public PluginInstanceActionItem(
        string pluginId,
        string slotId,
        string title,
        InstanceActionPlacement placement,
        int order,
        Action execute)
    {
        PluginId = pluginId;
        SlotId = slotId;
        FullId = $"{pluginId}:{slotId}";
        _title = string.IsNullOrWhiteSpace(title) ? slotId : title.Trim();
        Placement = placement;
        Order = order;
        ExecuteCommand = new RelayCommand(execute);
    }

    public string PluginId { get; }
    public string SlotId { get; }
    public string FullId { get; }
    [ObservableProperty] private string _title = string.Empty;
    public InstanceActionPlacement Placement { get; }
    public int Order { get; }
    public IRelayCommand ExecuteCommand { get; }
}

public sealed class PluginOverlayItem
{
    public PluginOverlayItem(
        string pluginId,
        string slotId,
        int zIndex,
        bool isHitTestVisible,
        Control content,
        bool workspaceOnly = false)
    {
        PluginId = pluginId;
        SlotId = slotId;
        FullId = $"{pluginId}:{slotId}";
        ZIndex = zIndex;
        IsHitTestVisible = isHitTestVisible;
        WorkspaceOnly = workspaceOnly;
        Content = content;
    }

    public string PluginId { get; }
    public string SlotId { get; }
    public string FullId { get; }
    public int ZIndex { get; }
    public bool IsHitTestVisible { get; }
    public bool WorkspaceOnly { get; }
    public Control Content { get; }
}

internal sealed class PluginInstanceTabRegistration
{
    public required string PluginId { get; init; }
    public required string SlotId { get; init; }
    public required string Title { get; set; }
    public required string? IconSvgData { get; init; }
    public required int Order { get; init; }
    public required Func<PluginInstanceInfo, Control?> Factory { get; init; }
    public string FullId => $"{PluginId}:{SlotId}";
}

internal sealed class PluginInstanceActionRegistration
{
    public required string PluginId { get; init; }
    public required string SlotId { get; init; }
    public required string Title { get; set; }
    public required InstanceActionPlacement Placement { get; init; }
    public required int Order { get; init; }
    public Func<PluginInstanceInfo, bool>? IsVisible { get; init; }
    public required Func<PluginInstanceInfo, System.Threading.Tasks.Task> ExecuteAsync { get; init; }
    public string FullId => $"{PluginId}:{SlotId}";
}

/// <summary>
/// Tracks and synchronizes all plugin-contributed UI slots across Sidebar, Home, EditInstance, and Overlays.
/// </summary>
internal sealed class PluginUiSlotRegistry
{
    private readonly object _lock = new();
    private readonly Action<string, Exception> _onRuntimeError;

    private readonly List<PluginSidebarPageItem> _sidebarPages = new();
    private readonly List<PluginHomeWidgetItem> _homeWidgets = new();
    private readonly List<PluginInstanceTabRegistration> _instanceTabs = new();
    private readonly List<PluginInstanceActionRegistration> _instanceActions = new();
    private readonly List<PluginOverlayItem> _overlays = new();

    public PluginUiSlotRegistry(Action<string, Exception> onRuntimeError)
    {
        _onRuntimeError = onRuntimeError;
    }

    public ObservableCollection<PluginSidebarPageItem> SidebarPages { get; } = new();
    public ObservableCollection<PluginHomeWidgetItem> TopHomeWidgets { get; } = new();
    public ObservableCollection<PluginHomeWidgetItem> BottomHomeWidgets { get; } = new();
    public ObservableCollection<PluginOverlayItem> Overlays { get; } = new();
    public ObservableCollection<PluginOverlayItem> WorkspaceOverlays { get; } = new();

    public event Action? SlotsChanged;

    public void RegisterSidebarPage(string pluginId, PluginSidebarPageDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor.Id))
            return;

        var item = new PluginSidebarPageItem(
            pluginId,
            descriptor.Id.Trim(),
            descriptor.Title,
            descriptor.Order,
            descriptor.IconSvgData,
            descriptor.Factory);

        lock (_lock)
        {
            foreach (var old in _sidebarPages.Where(x => string.Equals(x.FullId, item.FullId, StringComparison.OrdinalIgnoreCase)))
                old.Release();
            _sidebarPages.RemoveAll(x => string.Equals(x.FullId, item.FullId, StringComparison.OrdinalIgnoreCase));
            _sidebarPages.Add(item);
        }

        SyncSidebarPagesToUi();
        NotifySlotsChanged();
    }

    public void RegisterHomeWidget(string pluginId, PluginHomeWidgetDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor.Id))
            return;

        var slotId = descriptor.Id.Trim();
        var fullId = $"{pluginId}:{slotId}";

        PluginUiDispatch.Run(() =>
        {
            Control? built = null;
            try
            {
                built = descriptor.Factory();
            }
            catch (Exception ex)
            {
                _onRuntimeError(pluginId, ex);
            }

            if (built == null)
                return;

            var item = new PluginHomeWidgetItem(
                pluginId,
                slotId,
                descriptor.Title,
                descriptor.Placement,
                descriptor.Order,
                built);

            lock (_lock)
            {
                _homeWidgets.RemoveAll(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase));
                _homeWidgets.Add(item);
            }

            SyncHomeWidgetsLockedOrOnUi();
            NotifySlotsChanged();
        });
    }

    public void RegisterInstanceTab(string pluginId, PluginInstanceTabDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor.Id))
            return;

        var reg = new PluginInstanceTabRegistration
        {
            PluginId = pluginId,
            SlotId = descriptor.Id.Trim(),
            Title = string.IsNullOrWhiteSpace(descriptor.Title) ? descriptor.Id.Trim() : descriptor.Title.Trim(),
            IconSvgData = descriptor.IconSvgData,
            Order = descriptor.Order,
            Factory = descriptor.Factory
        };

        lock (_lock)
        {
            _instanceTabs.RemoveAll(x => string.Equals(x.FullId, reg.FullId, StringComparison.OrdinalIgnoreCase));
            _instanceTabs.Add(reg);
        }

        NotifySlotsChanged();
    }

    public void RegisterInstanceAction(string pluginId, PluginInstanceActionDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor.Id))
            return;

        var reg = new PluginInstanceActionRegistration
        {
            PluginId = pluginId,
            SlotId = descriptor.Id.Trim(),
            Title = string.IsNullOrWhiteSpace(descriptor.Title) ? descriptor.Id.Trim() : descriptor.Title.Trim(),
            Placement = descriptor.Placement,
            Order = descriptor.Order,
            IsVisible = descriptor.IsVisible,
            ExecuteAsync = descriptor.ExecuteAsync
        };

        lock (_lock)
        {
            _instanceActions.RemoveAll(x => string.Equals(x.FullId, reg.FullId, StringComparison.OrdinalIgnoreCase));
            _instanceActions.Add(reg);
        }

        NotifySlotsChanged();
    }

    public void RegisterOverlayControl(string pluginId, PluginOverlayDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor.Id))
            return;

        var slotId = descriptor.Id.Trim();
        var fullId = $"{pluginId}:{slotId}";

        PluginUiDispatch.Run(() =>
        {
            Control? built = null;
            try
            {
                built = descriptor.Factory();
            }
            catch (Exception ex)
            {
                _onRuntimeError(pluginId, ex);
            }

            if (built == null)
                return;

            built.ZIndex = descriptor.ZIndex;
            built.IsHitTestVisible = descriptor.IsHitTestVisible;

            var item = new PluginOverlayItem(pluginId, slotId, descriptor.ZIndex, descriptor.IsHitTestVisible, built, descriptor.WorkspaceOnly);

            lock (_lock)
            {
                _overlays.RemoveAll(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase));
                _overlays.Add(item);
            }

            SyncOverlaysToUi();
            NotifySlotsChanged();
        });
    }

    public void UnregisterSlot(string pluginId, string slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId))
            return;

        var fullId = $"{pluginId}:{slotId.Trim()}";
        bool changed = false;

        lock (_lock)
        {
            foreach (var p in _sidebarPages.Where(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase)))
                p.Release();

            changed |= _sidebarPages.RemoveAll(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase)) > 0;
            changed |= _homeWidgets.RemoveAll(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase)) > 0;
            changed |= _instanceTabs.RemoveAll(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase)) > 0;
            changed |= _instanceActions.RemoveAll(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase)) > 0;
            changed |= _overlays.RemoveAll(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase)) > 0;
        }

        if (changed)
        {
            SyncSidebarPagesToUi();
            PluginUiDispatch.Run(SyncHomeWidgetsLockedOrOnUi);
            SyncOverlaysToUi();
            NotifySlotsChanged();
        }
    }

    public void UpdateSlotTitle(string pluginId, string slotId, string title)
    {
        if (string.IsNullOrWhiteSpace(slotId) || string.IsNullOrWhiteSpace(title))
            return;

        var fullId = $"{pluginId}:{slotId.Trim()}";
        var trimmed = title.Trim();
        bool changed = false;
        PluginSidebarPageItem? sidebarMatch = null;
        PluginHomeWidgetItem? homeMatch = null;

        lock (_lock)
        {
            sidebarMatch = _sidebarPages.FirstOrDefault(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase));
            homeMatch = _homeWidgets.FirstOrDefault(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase));

            var tabReg = _instanceTabs.FirstOrDefault(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase));
            if (tabReg != null && !string.Equals(tabReg.Title, trimmed, StringComparison.Ordinal))
            {
                tabReg.Title = trimmed;
                changed = true;
            }

            var actReg = _instanceActions.FirstOrDefault(x => string.Equals(x.FullId, fullId, StringComparison.OrdinalIgnoreCase));
            if (actReg != null && !string.Equals(actReg.Title, trimmed, StringComparison.Ordinal))
            {
                actReg.Title = trimmed;
                changed = true;
            }
        }

        if (sidebarMatch != null && !string.Equals(sidebarMatch.Title, trimmed, StringComparison.Ordinal))
        {
            PluginUiDispatch.Run(() => sidebarMatch.Title = trimmed);
            changed = true;
        }

        if (homeMatch != null && !string.Equals(homeMatch.Title, trimmed, StringComparison.Ordinal))
        {
            PluginUiDispatch.Run(() => homeMatch.Title = trimmed);
            changed = true;
        }

        if (changed)
            NotifySlotsChanged();
    }

    public void ClearPluginSlots(string pluginId)
    {
        bool changed = false;
        lock (_lock)
        {
            foreach (var p in _sidebarPages.Where(x => string.Equals(x.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)))
                p.Release();

            changed |= _sidebarPages.RemoveAll(x => string.Equals(x.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)) > 0;
            changed |= _homeWidgets.RemoveAll(x => string.Equals(x.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)) > 0;
            changed |= _instanceTabs.RemoveAll(x => string.Equals(x.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)) > 0;
            changed |= _instanceActions.RemoveAll(x => string.Equals(x.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)) > 0;
            changed |= _overlays.RemoveAll(x => string.Equals(x.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)) > 0;
        }

        if (changed)
        {
            SyncSidebarPagesToUi();
            PluginUiDispatch.Run(SyncHomeWidgetsLockedOrOnUi);
            SyncOverlaysToUi();
            NotifySlotsChanged();
        }
    }

    public void ClearAll()
    {
        lock (_lock)
        {
            foreach (var p in _sidebarPages)
                p.Release();
            _sidebarPages.Clear();
            _homeWidgets.Clear();
            _instanceTabs.Clear();
            _instanceActions.Clear();
            _overlays.Clear();
        }

        SyncSidebarPagesToUi();
        PluginUiDispatch.Run(SyncHomeWidgetsLockedOrOnUi);
        SyncOverlaysToUi();
        NotifySlotsChanged();
    }

    public IReadOnlyList<PluginInstanceTabItem> BuildInstanceTabs()
    {
        lock (_lock)
        {
            return _instanceTabs
                .OrderBy(t => t.Order)
                .ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase)
                .Select(t => new PluginInstanceTabItem(t.PluginId, t.SlotId, t.Title, t.Order, t.IconSvgData, TabFactory(t)))
                .ToList();
        }
    }

    private Func<PluginInstanceInfo, Control?> TabFactory(PluginInstanceTabRegistration registration)
    {
        var weak = new WeakReference<PluginInstanceTabRegistration>(registration);
        return info =>
        {
            if (!weak.TryGetTarget(out var tab)) return null;
            lock (_lock) if (!_instanceTabs.Contains(tab)) return null;
            return tab.Factory(info);
        };
    }

    public IReadOnlyList<PluginInstanceActionItem> BuildInstanceActions(
        PluginInstanceInfo instance,
        InstanceActionPlacement placement)
    {
        List<PluginInstanceActionRegistration> snapshot;
        lock (_lock)
        {
            snapshot = _instanceActions
                .Where(a => a.Placement == placement)
                .OrderBy(a => a.Order)
                .ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var result = new List<PluginInstanceActionItem>(snapshot.Count);
        foreach (var reg in snapshot)
        {
            bool visible = true;
            if (reg.IsVisible != null)
            {
                try
                {
                    visible = reg.IsVisible(instance);
                }
                catch (Exception ex)
                {
                    _onRuntimeError(reg.PluginId, ex);
                    visible = false;
                }
            }

            if (!visible)
                continue;

            var weak = new WeakReference<PluginInstanceActionRegistration>(reg);
            result.Add(new PluginInstanceActionItem(
                reg.PluginId,
                reg.SlotId,
                reg.Title,
                reg.Placement,
                reg.Order,
                () =>
                {
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        if (!weak.TryGetTarget(out var captured)) return;
                        lock (_lock) if (!_instanceActions.Contains(captured)) return;
                        try
                        {
                            await captured.ExecuteAsync(instance).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _onRuntimeError(captured.PluginId, ex);
                        }
                    });
                }));
        }

        return result;
    }

    private void SyncSidebarPagesToUi()
    {
        List<PluginSidebarPageItem> snapshot;
        lock (_lock)
        {
            snapshot = _sidebarPages
                .OrderBy(p => p.Order)
                .ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        PluginUiDispatch.Run(() =>
        {
            SidebarPages.Clear();
            foreach (var item in snapshot)
                SidebarPages.Add(item);
        });
    }

    private void SyncHomeWidgetsLockedOrOnUi()
    {
        List<PluginHomeWidgetItem> top;
        List<PluginHomeWidgetItem> bottom;
        lock (_lock)
        {
            top = _homeWidgets
                .Where(w => w.Placement == HomeWidgetPlacement.Top)
                .OrderBy(w => w.Order)
                .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
            bottom = _homeWidgets
                .Where(w => w.Placement == HomeWidgetPlacement.Bottom)
                .OrderBy(w => w.Order)
                .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        TopHomeWidgets.Clear();
        foreach (var item in top)
            TopHomeWidgets.Add(item);

        BottomHomeWidgets.Clear();
        foreach (var item in bottom)
            BottomHomeWidgets.Add(item);
    }

    private void SyncOverlaysToUi()
    {
        List<PluginOverlayItem> full;
        List<PluginOverlayItem> workspace;
        lock (_lock)
        {
            full = _overlays.Where(o => !o.WorkspaceOnly).OrderBy(o => o.ZIndex).ToList();
            workspace = _overlays.Where(o => o.WorkspaceOnly).OrderBy(o => o.ZIndex).ToList();
        }

        PluginUiDispatch.Run(() =>
        {
            Overlays.Clear();
            foreach (var item in full)
                Overlays.Add(item);

            WorkspaceOverlays.Clear();
            foreach (var item in workspace)
                WorkspaceOverlays.Add(item);
        });
    }

    private void NotifySlotsChanged() => PluginUiDispatch.Run(() => SlotsChanged?.Invoke());
}
