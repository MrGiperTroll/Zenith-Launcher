using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ZenithLauncher.PluginApi;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Services.Plugins.Ui;

public sealed partial class PluginVisualPatchService
{
    private sealed record Layer(PluginLifecycleScope Scope, string Key, int Order, Action<SurfacePatchContext> Apply, long Id);
    private readonly List<Layer> _layers = new();
    private event Action<string>? SurfaceChanged;

    internal IPluginSurfaceService CreateScopedSurfaces(PluginLifecycleScope scope) => new Surfaces(this, scope);

    private sealed class Surfaces(PluginVisualPatchService owner, PluginLifecycleScope scope) : IPluginSurfaceService
    {
        public IDisposable RegisterInterceptor(string target, Action<SurfacePatchContext> intercept, int order)
        {
            Dispatcher.UIThread.VerifyAccess();
            scope.LifetimeToken.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            ArgumentNullException.ThrowIfNull(intercept);
            var layer = new Layer(scope, target.ToLowerInvariant(), order, intercept, System.Threading.Interlocked.Increment(ref owner._nextSequence));
            owner._layers.Add(layer);
            var handle = scope.Track(() => PluginUiDispatch.Run(() =>
            {
                if (owner._layers.Remove(layer)) owner.SurfaceChanged?.Invoke(layer.Key);
            }));
            owner.SurfaceChanged?.Invoke(layer.Key);
            return handle;
        }
    }

    // Each mount owns its original child, including when a replacement hides it from the tree.
    internal IDisposable MountSurface(Border host, string target) => new Mount(this, host, target.ToLowerInvariant());

    private sealed class Mount : IDisposable
    {
        private readonly PluginVisualPatchService _owner;
        private readonly Border _host;
        private readonly string _key;
        private readonly Control _original;
        private readonly List<Action> _undo = new();

        public Mount(PluginVisualPatchService owner, Border host, string key)
        {
            _owner = owner;
            _host = host;
            _key = key;
            _original = host.Child!;
            _owner.SurfaceChanged += Refresh;
            Refresh(key);
        }

        private void Reset()
        {
            if (_undo.Count == 0 && ReferenceEquals(_host.Child, _original)) return;
            _host.Child = null;
            ExecuteRevertActions(_undo);
            _undo.Clear();
            DetachFromParent(_original);
            _host.Child = _original;
        }

        private void Refresh(string key)
        {
            if (key != _key) return;
            Reset();
            foreach (var layer in _owner._layers.Where(l => l.Key == key).OrderBy(l => l.Order).ToArray())
            {
                if (layer.Scope.IsRolledBack) continue;
                var current = _host.Child!;
                var undo = new List<Action>();
                var context = new SurfacePatchContext(key, _original, current, _host.DataContext, undo.Add);
                _host.Child = null;
                try
                {
                    layer.Apply(context);
                    if (context.CurrentControl.Parent != null) throw new InvalidOperationException("Surface already mounted.");
                    _host.Child = context.CurrentControl;
                    _undo.AddRange(undo);
                }
                catch (Exception ex)
                {
                    ExecuteRevertActions(undo);
                    DetachFromParent(current);
                    _host.Child = current;
                    LauncherLog.Warn($"[Plugin:{layer.Scope.PluginId}] Surface {key}: {ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            _owner.SurfaceChanged -= Refresh;
            Reset();
        }
    }
}

/// <summary>Attach to the host so visibility, bindings and modal gestures survive replacements.</summary>
public sealed class PluginSurface : AvaloniaObject
{
    public static readonly AttachedProperty<string?> TargetProperty =
        AvaloniaProperty.RegisterAttached<PluginSurface, Border, string?>("Target");
    public static void SetTarget(Border host, string? value) => host.SetValue(TargetProperty, value);
    public static string? GetTarget(Border host) => host.GetValue(TargetProperty);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, SurfaceHostBinding> s_bindings = new();

    private sealed class SurfaceHostBinding
    {
        private readonly Border _host;
        private IDisposable? _mount;
        private bool _attached;

        public SurfaceHostBinding(Border host)
        {
            _host = host;
            _attached = TopLevel.GetTopLevel(host) != null;
            host.AttachedToVisualTree += (_, _) => { _attached = true; Sync(); };
            host.DetachedFromVisualTree += (_, _) => { _attached = false; Sync(); };
            host.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.IsVisibleProperty) Sync();
            };
        }

        public void Sync()
        {
            _mount?.Dispose();
            _mount = null;
            if (_attached && _host.IsVisible && _host.Child != null && GetTarget(_host) is { } key &&
                TopLevel.GetTopLevel(_host)?.DataContext is MainWindowViewModel vm)
            {
                _mount = vm.VisualPatchService.MountSurface(_host, key);
            }
        }
    }

    static PluginSurface()
    {
        TargetProperty.Changed.AddClassHandler<Border>((host, _) =>
        {
            var binding = s_bindings.GetValue(host, static b => new SurfaceHostBinding(b));
            binding.Sync();
        });
    }
}
