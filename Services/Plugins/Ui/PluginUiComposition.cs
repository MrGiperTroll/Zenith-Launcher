using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Ui;

// A rendered control can outlive its page (focus, input queues, template recycling).
// Keep a revocable host delegate in its event handlers, never the plugin delegate.
internal sealed class PluginUiCallbacks(string pluginId, PluginLifecycleScope? scope = null) : IDisposable
{
    private sealed class Callback(PluginUiCallbacks owner, Action<object?> handler)
    {
        internal Action<object?>? Handler = handler;
        internal void Invoke() => Invoke(null);
        internal void Invoke(object? value)
        {
            using var lease = owner.Scope?.TryEnter();
            if (owner.Scope != null && lease == null) return;
            try { Volatile.Read(ref Handler)?.Invoke(value); }
            catch (Exception ex) { owner.Report(ex); }
        }
    }

    // Only live controls keep callbacks alive. Repeated renders do not accumulate registrations.
    private readonly ConditionalWeakTable<Callback, object> _live = new();
    private PluginLifecycleScope? Scope => scope;
    private bool _disposed;
    private void Report(Exception error) => LauncherLog.Warn($"[Plugin:{pluginId}] UI callback: {error.Message}");

    private Callback Track(Action<object?> action)
    {
        lock (_live)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var callback = new Callback(this, action);
            _live.Add(callback, this);
            return callback;
        }
    }

    internal Action Click(Action click) => Track(_ => click()).Invoke;
    internal Action<object?> Change(Action<object?> change) => Track(change).Invoke;

    public void Dispose()
    {
        lock (_live)
        {
            _disposed = true;
            foreach (var entry in _live) Interlocked.Exchange(ref entry.Key.Handler, null);
            _live.Clear();
        }
    }
}

internal sealed class PluginUiComposition : IPluginUiBuilderService, IDisposable
{
    private readonly PluginLifecycleScope _scope;
    private readonly ConditionalWeakTable<IDisposable, object> _live = new();

    internal PluginUiComposition(PluginLifecycleScope scope)
    {
        _scope = scope;
        scope.RegisterDisposable(this);
    }

    public IPluginUiView Create(Action<PluginUiBuilder> build)
    {
        Dispatcher.UIThread.VerifyAccess();
        _scope.LifetimeToken.ThrowIfCancellationRequested();
        var view = new View(_scope, _live);
        _live.Add(view, this);
        view.Update(build);
        return view;
    }

    public IDataTemplate Template(Action<PluginUiBuilder, string> build)
    {
        Dispatcher.UIThread.VerifyAccess();
        _scope.LifetimeToken.ThrowIfCancellationRequested();
        var template = new StringTemplate(this, build);
        _live.Add(template, this);
        return template;
    }

    private sealed class StringTemplate(PluginUiComposition owner, Action<PluginUiBuilder, string> build) : IDataTemplate, IDisposable
    {
        private Action<PluginUiBuilder, string>? _build = build;
        public bool Match(object? data) => data is string && _build != null;
        public Control? Build(object? data) => data is string value && _build is { } render && !owner._scope.IsRolledBack
            ? owner.Create(ui => render(ui, value)).Root : null;
        public void Dispose() => _build = null;
    }

    private sealed class View : IPluginUiView
    {
        private readonly PluginLifecycleScope _scope;
        private readonly ConditionalWeakTable<IDisposable, object> _live;
        private readonly PluginDeclarativeSurface _surface = new();
        private PluginUiCallbacks? _callbacks;
        private bool _disposed;

        public View(PluginLifecycleScope scope, ConditionalWeakTable<IDisposable, object> live)
        {
            _scope = scope;
            _live = live;
            // Keep the view alive as long as the root is mounted, even for temporary factories.
            Root.Tag = this;
        }

        public Control Root => _surface.HostControl;

        public void Update(Action<PluginUiBuilder> build)
        {
            Dispatcher.UIThread.VerifyAccess();
            ObjectDisposedException.ThrowIf(_disposed, this);
            _scope.LifetimeToken.ThrowIfCancellationRequested();
            using var lease = _scope.TryEnter() ?? throw new ObjectDisposedException(_scope.PluginId);
            var tree = new PluginUiBuilder();
            build(tree);
            _scope.LifetimeToken.ThrowIfCancellationRequested();
            var next = new PluginUiCallbacks(_scope.PluginId, _scope);
            _live.Add(next, _live);
            var blocks = tree.Nodes.Select(n => Convert(n, next)).ToArray();
            _callbacks?.Dispose();
            _callbacks = next;
            _surface.Update(blocks);
        }

        private static PluginUiBlock Convert(PluginUiBuilder.Node node, PluginUiCallbacks callbacks) => new()
        {
            Type = node.Type, Text = node.Text, Title = node.Title, Subtitle = node.Subtitle, Id = node.Id,
            Muted = node.Muted, Label = node.Label, Tone = node.Tone, Style = node.Style, IsEnabled = node.Enabled,
            BoolValue = node.Checked, NumberValue = node.Value, MaxValue = node.Maximum, IsIndeterminate = node.Indeterminate,
            Placeholder = node.Placeholder, Options = node.Options ?? [], Wrap = node.Wrap, Spacing = node.Spacing,
            OnClick = node.Click == null ? null : callbacks.Click(node.Click),
            OnChange = node.Change == null ? null : callbacks.Change(node.Change),
            Children = node.Children?.Select(child => Convert(child, callbacks)).ToArray() ?? []
        };

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _callbacks?.Dispose();
            PluginUiDispatch.Run(() =>
            {
                Root.Tag = null;
                _surface.Clear();
            });
        }
    }

    public void Dispose()
    {
        foreach (var item in _live) item.Key.Dispose();
        _live.Clear();
    }
}
