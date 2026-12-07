using System;
using System.Threading;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Ui;

public sealed partial class PluginVisualPatchService
{
    private sealed class PatchRegistrationHandle : IDisposable
    {
        private readonly Action _disposeAction;
        private readonly PluginLifecycleScope? _scope;
        private int _disposed;

        public PatchRegistrationHandle(Action disposeAction, PluginLifecycleScope? scope)
        {
            _disposeAction = disposeAction;
            _scope = scope;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _scope?.UnregisterDisposable(this);
            _disposeAction();
        }
    }

    private sealed class DelegateScreenInterceptor : IScreenInterceptor
    {
        private readonly Action<ScreenPatchContext> _intercept;

        public DelegateScreenInterceptor(LauncherScreenId targetScreen, Action<ScreenPatchContext> intercept, int order)
        {
            TargetScreen = targetScreen;
            _intercept = intercept;
            Order = order;
        }

        public LauncherScreenId TargetScreen { get; }
        public int Order { get; }
        public void Intercept(ScreenPatchContext context) => _intercept(context);
    }

    private sealed class ScopedPluginUiPatchService : IPluginUiPatchService
    {
        private readonly string _pluginId;
        private readonly PluginVisualPatchService _inner;
        private readonly PluginLifecycleScope? _scope;

        public ScopedPluginUiPatchService(string pluginId, PluginVisualPatchService inner, PluginLifecycleScope? scope)
        {
            _pluginId = pluginId;
            _inner = inner;
            _scope = scope;
        }

        public IDisposable RegisterScreenInterceptor(IScreenInterceptor interceptor) =>
            _inner.RegisterScreenInterceptor(_pluginId, interceptor, _scope);

        public IDisposable RegisterScreenInterceptor(LauncherScreenId screenId, Action<ScreenPatchContext> intercept, int order = 100)
        {
            ArgumentNullException.ThrowIfNull(intercept);
            return _inner.RegisterScreenInterceptor(_pluginId, new DelegateScreenInterceptor(screenId, intercept, order), _scope);
        }

        public IDisposable RegisterVisualPatch(VisualPatchDescriptor descriptor) =>
            _inner.RegisterVisualPatch(_pluginId, descriptor, _scope);
    }
}
