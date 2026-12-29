using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins.Ui;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Thread-safe registry exposing launcher services to full-trust managed plugins via IServiceProvider.
/// </summary>
public sealed partial class PluginServiceRegistry : IServiceProvider
{
    internal PluginExchange Exchange { get; } = new();
    internal PluginOperations Operations { get; } = new();
    private readonly ConcurrentDictionary<Type, object> _instances = new();
    private readonly ConcurrentDictionary<Type, Func<object?>> _factories = new();
    private readonly ConcurrentDictionary<Type, Layer[]> _layers = new();
    private long _sequence;

    private sealed record Layer(PluginLifecycleScope Owner, PluginServiceInterceptor Intercept, int Priority, long Sequence);

    internal IPluginServiceMiddleware Middleware(PluginLifecycleScope owner) => new ScopedMiddleware(this, owner);

    private sealed class ScopedMiddleware(PluginServiceRegistry registry, PluginLifecycleScope scope) : IPluginServiceMiddleware
    {
        public IDisposable Intercept<T>(PluginServiceInterceptor interceptor, int priority) where T : class
        {
            ArgumentNullException.ThrowIfNull(interceptor);
            scope.LifetimeToken.ThrowIfCancellationRequested();
            var type = typeof(T);
            if (!registry._layers.ContainsKey(type)) throw new NotSupportedException($"No pipeline for {type.FullName}.");
            var layer = new Layer(scope, interceptor, priority, Interlocked.Increment(ref registry._sequence));
            registry._layers.AddOrUpdate(type, [layer], (_, current) => current.Append(layer)
                .OrderByDescending(l => l.Priority).ThenBy(l => l.Sequence).ToArray());
            return scope.Track(() => registry._layers.AddOrUpdate(type, [], (_, current) =>
                current.Where(l => l.Sequence != layer.Sequence).ToArray()));
        }
    }

    internal T RegisterPipeline<T>(T service) where T : class
    {
        if (service is InstanceService profiles) profiles.Operations = Operations;
        if (service is AccountService accounts) accounts.Operations = Operations;
        var proxy = Wrap(service);
        Register(proxy);
        return proxy;
    }

    internal T Wrap<T>(T service) where T : class
    {
        _layers.TryAdd(typeof(T), []);
        var proxy = DispatchProxy.Create<T, Pipeline>();
        var pipeline = (Pipeline)(object)proxy;
        pipeline.Registry = this;
        pipeline.ServiceType = typeof(T);
        pipeline.Target = service;
        return proxy;
    }

    internal static object Original(object service) => service is Pipeline proxy ? proxy.Target : service;

    // A cached interface stays live across reloads. Only a single invocation holds a layer snapshot.
    private class Pipeline : DispatchProxy
    {
        internal PluginServiceRegistry Registry = null!;
        internal Type ServiceType = null!;
        internal object Target = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var method = targetMethod!;
            // Subscriptions and internal profile transactions stay paired with their original owner.
            if (!method.IsPublic || method.Name.StartsWith("add_", StringComparison.Ordinal) ||
                method.Name.StartsWith("remove_", StringComparison.Ordinal) ||
                !Registry._layers.TryGetValue(ServiceType, out var layers) || layers.Length == 0)
                return InvokeTarget(method, args);

            return InvokeLayers(method, args, layers);
        }

        // Keep the recursive continuation and its captured state off the common, empty path.
        private object? InvokeLayers(MethodInfo method, object?[]? args, Layer[] layers)
        {
            var call = new PluginServiceCall(ServiceType, method, args ?? []);
            object? Run(int index)
            {
                while (index < layers.Length && layers[index].Owner.IsRolledBack) index++;
                if (index == layers.Length) return InvokeTarget(method, call.Arguments);
                int continued = 0;
                var lease = layers[index].Owner.TryEnter();
                if (lease == null) return Run(index + 1);
                try
                {
                    var result = layers[index].Intercept(call, Continue);
                    if (result is Task task)
                        _ = task.ContinueWith(static (_, state) => ((IDisposable)state!).Dispose(), lease,
                            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    else lease.Dispose();
                    return result;
                }
                catch { lease.Dispose(); throw; }
                object? Continue()
                {
                    if (Interlocked.Exchange(ref continued, 1) != 0)
                        throw new InvalidOperationException("A service interceptor can only continue once.");
                    return Run(index + 1);
                }
            }
            return Run(0);
        }

        private object? InvokeTarget(MethodInfo method, object?[]? args)
        {
            try { return method.Invoke(Target, args); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Throw(ex.InnerException);
                throw;
            }
        }
    }

    public void Register<T>(T instance) where T : class => Register(typeof(T), instance);

    public void Register(Type serviceType, object instance)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        ArgumentNullException.ThrowIfNull(instance);
        if (_owner != null)
        {
            SetOverride(serviceType, () => instance);
            return;
        }
        _instances[serviceType] = instance;
        _factories.TryRemove(serviceType, out _);
    }

    public void RegisterFactory<T>(Func<T?> factory) where T : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (_owner != null)
        {
            SetOverride(typeof(T), factory);
            return;
        }
        _factories[typeof(T)] = () => factory();
    }

    public void Unregister<T>()
    {
        if (_owner != null)
        {
            RemoveOverrides(typeof(T));
            return;
        }
        _instances.TryRemove(typeof(T), out _);
        _factories.TryRemove(typeof(T), out _);
    }

    public void Clear()
    {
        if (_owner != null)
        {
            RemoveOverrides();
            return;
        }
        lock (_overrides) _overrides.Clear();
        _instances.Clear();
        _factories.Clear();
        _layers.Clear();
    }

    public object? GetService(Type serviceType)
    {
        if (serviceType == null)
            return null;

        if (_scopedServices != null) return _scopedServices.GetService(serviceType);
        if (FindOverride(serviceType) is { } resolve)
        {
            try { return resolve(); }
            catch (Exception ex) { LauncherLog.Warn($"[Plugins] Service factory: {ex.Message}"); return null; }
        }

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
    private readonly bool _isBuiltInAiFullTrust;
    private readonly Func<AiCrashDoctorService?>? _resolveAiCrashDoctor;
    private readonly PluginServiceRegistry? _scopedRegistry;
    private PluginUiComposition? _composition;

    public PluginScopedServiceProvider(
        IPluginHost scopedHost,
        PluginServiceRegistry? rootRegistry,
        IPluginModalService? modalService,
        IPluginThemeService? themeService,
        IPluginUiPatchService? uiPatchService,
        bool isFullTrust,
        IPluginCatalogService? catalogService = null,
        IPluginJavaService? javaService = null,
        IPluginModAuditService? modAuditService = null,
        bool isBuiltInAiFullTrust = false,
        Func<AiCrashDoctorService?>? resolveAiCrashDoctor = null)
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
        _isBuiltInAiFullTrust = isBuiltInAiFullTrust;
        _resolveAiCrashDoctor = resolveAiCrashDoctor;
        if (isFullTrust && rootRegistry != null && scopedHost is PluginScopedHost { LifecycleScope: { } owner })
            _scopedRegistry = new PluginServiceRegistry(rootRegistry, owner, this);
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

        if (serviceType == typeof(AiCrashDoctorService))
            return _isFullTrust || _isBuiltInAiFullTrust ? _resolveAiCrashDoctor?.Invoke() : null;

        if (_rootRegistry != null && _scopedHost is PluginScopedHost { LifecycleScope: { } owner })
        {
            if (serviceType == typeof(IPluginEventBus) || serviceType == typeof(IPluginCommandRegistry))
                return new PluginExchange.Endpoint(_rootRegistry.Exchange, owner, isFullTrust: _isFullTrust);
            if (serviceType == typeof(IPluginOperationHooks)) return new PluginOperations.Scoped(_rootRegistry.Operations, owner);
        }

        if (!_isFullTrust || _rootRegistry == null)
            return null;

        if (_scopedHost is PluginScopedHost { LifecycleScope: { } scope })
        {
            if (serviceType == typeof(PluginServiceRegistry)) return _scopedRegistry;
            if (serviceType == typeof(IPluginUiBuilderService)) return _composition ??= new PluginUiComposition(scope);
            if (serviceType == typeof(IPluginServiceMiddleware)) return _rootRegistry.Middleware(scope);
            if (serviceType == typeof(IPluginContentRegistry))
                return _rootRegistry.TryGet<ContentProviders>()?.For(scope);
            if (serviceType == typeof(IPluginNavigationService))
                return _rootRegistry.TryGet<NavigationViewModel>()?.CreateScopedNavigation(scope);
            if (serviceType == typeof(IPluginSurfaceService))
                return _rootRegistry.TryGet<PluginVisualPatchService>()?.CreateScopedSurfaces(scope);
        }

        return _rootRegistry.GetService(serviceType);
    }
}
