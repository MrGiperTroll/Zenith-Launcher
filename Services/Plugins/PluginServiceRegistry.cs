using System;
using System.Collections.Concurrent;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins.Ui;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Thread-safe registry exposing launcher services to full-trust managed plugins via IServiceProvider.
/// </summary>
public sealed class PluginServiceRegistry : IServiceProvider
{
    private readonly ConcurrentDictionary<Type, object> _instances = new();
    private readonly ConcurrentDictionary<Type, Func<object?>> _factories = new();

    public void Register<T>(T instance) where T : class
    {
        ArgumentNullException.ThrowIfNull(instance);
        _instances[typeof(T)] = instance;
        _factories.TryRemove(typeof(T), out _);
    }

    public void Register(Type serviceType, object instance)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        ArgumentNullException.ThrowIfNull(instance);
        _instances[serviceType] = instance;
        _factories.TryRemove(serviceType, out _);
    }

    public void RegisterFactory<T>(Func<T?> factory) where T : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factories[typeof(T)] = () => factory();
    }

    public void Unregister<T>()
    {
        _instances.TryRemove(typeof(T), out _);
        _factories.TryRemove(typeof(T), out _);
    }

    public void Clear()
    {
        _instances.Clear();
        _factories.Clear();
    }

    public object? GetService(Type serviceType)
    {
        if (serviceType == null)
            return null;

        if (_instances.TryGetValue(serviceType, out var direct))
            return direct;

        if (_factories.TryGetValue(serviceType, out var factory))
        {
            try { return factory(); }
            catch { return null; }
        }

        return null;
    }

    public T? TryGet<T>() where T : class => GetService(typeof(T)) as T;
}

/// <summary>
/// Per-plugin service provider injecting scoped v2 plugin services for all plugins
/// while gating core launcher host services to full-trust managed plugins.
/// </summary>
internal sealed class PluginScopedServiceProvider : IServiceProvider
{
    private readonly IPluginHost _scopedHost;
    private readonly PluginServiceRegistry? _rootRegistry;
    private readonly IPluginModalService? _modalService;
    private readonly IPluginThemeService? _themeService;
    private readonly IPluginUiPatchService? _uiPatchService;
    private readonly IPluginCatalogService? _catalogService;
    private readonly IPluginJavaService? _javaService;
    private readonly IPluginModAuditService? _modAuditService;
    private readonly bool _isFullTrust;

    public PluginScopedServiceProvider(
        IPluginHost scopedHost,
        PluginServiceRegistry? rootRegistry,
        IPluginModalService? modalService,
        IPluginThemeService? themeService,
        IPluginUiPatchService? uiPatchService,
        bool isFullTrust,
        IPluginCatalogService? catalogService = null,
        IPluginJavaService? javaService = null,
        IPluginModAuditService? modAuditService = null)
    {
        _scopedHost = scopedHost;
        _rootRegistry = rootRegistry;
        _modalService = modalService;
        _themeService = themeService;
        _uiPatchService = uiPatchService;
        _isFullTrust = isFullTrust;
        _catalogService = catalogService;
        _javaService = javaService;
        _modAuditService = modAuditService;
    }

    public object? GetService(Type serviceType)
    {
        if (serviceType == null)
            return null;

        if (serviceType == typeof(IPluginHost))
            return _scopedHost;

        if (serviceType == typeof(IPluginModalService))
            return _modalService;

        if (serviceType == typeof(IPluginThemeService))
            return _themeService;

        if (serviceType == typeof(IPluginUiPatchService))
            return _uiPatchService;

        if (serviceType == typeof(IPluginCatalogService))
            return _catalogService;

        if (serviceType == typeof(IPluginJavaService))
            return _javaService;

        if (serviceType == typeof(IPluginModAuditService))
            return _modAuditService;

        if (!_isFullTrust || _rootRegistry == null)
            return null;

        if (_scopedHost is PluginScopedHost { LifecycleScope: { } scope })
        {
            if (serviceType == typeof(IPluginNavigationService))
                return _rootRegistry.TryGet<NavigationViewModel>()?.CreateScopedNavigation(scope);
            if (serviceType == typeof(IPluginSurfaceService))
                return _rootRegistry.TryGet<PluginVisualPatchService>()?.CreateScopedSurfaces(scope);
        }

        return _rootRegistry.GetService(serviceType);
    }
}
