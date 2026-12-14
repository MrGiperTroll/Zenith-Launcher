using System;
using System.Collections.Generic;
using System.Linq;

namespace ZenithLauncher.Services.Plugins;

// Managed v2 plugins can also request the concrete registry. Keep writes made through
// that legacy API scoped, including when another plugin overrides the same type later.
public sealed partial class PluginServiceRegistry
{
    private sealed record Override(PluginLifecycleScope Owner, Type Type, Func<object?> Resolve);
    private readonly List<Override> _overrides;
    private readonly PluginLifecycleScope? _owner;
    private readonly IServiceProvider? _scopedServices;

    public PluginServiceRegistry() => _overrides = [];

    internal PluginServiceRegistry(PluginServiceRegistry root, PluginLifecycleScope owner, IServiceProvider services)
    {
        _overrides = root._overrides;
        _owner = owner;
        _scopedServices = services;
        owner.OnRollback(() => RemoveOverrides());
    }

    private void SetOverride(Type type, Func<object?> factory)
    {
        lock (_overrides)
        {
            if (_owner!.IsRolledBack) throw new ObjectDisposedException(_owner.PluginId);
            _overrides.RemoveAll(o => o.Owner == _owner && o.Type == type);
            _overrides.Add(new(_owner, type, factory));
        }
    }

    private void RemoveOverrides(Type? type = null)
    {
        lock (_overrides) _overrides.RemoveAll(o => o.Owner == _owner && (type == null || o.Type == type));
    }

    private Func<object?>? FindOverride(Type type)
    {
        lock (_overrides) return _overrides.LastOrDefault(o => o.Type == type && !o.Owner.IsRolledBack)?.Resolve;
    }
}
