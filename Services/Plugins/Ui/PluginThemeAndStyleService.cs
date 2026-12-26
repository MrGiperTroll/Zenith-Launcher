using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using ZenithLauncher.PluginApi;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Services.Plugins.Ui;

/// <summary>
/// Manages per-plugin runtime theme brush overrides, injected Avalonia Styles, and ResourceDictionaries
/// with stacked override resolution and deterministic rollback on disable/unload.
/// </summary>
public sealed class PluginThemeAndStyleService : IDisposable
{
    private sealed class BrushOverrideEntry
    {
        public string PluginId { get; init; } = string.Empty;
        public string Key { get; init; } = string.Empty;
        public string Hex { get; init; } = string.Empty;
        public IBrush Brush { get; init; } = Brushes.Transparent;
    }

    private sealed class BaselineEntry
    {
        public bool HasLocalValue { get; init; }
        public object? LocalValue { get; init; }
    }

    private readonly object _lock = new();
    private readonly List<BrushOverrideEntry> _brushOverrides = new();
    private readonly Dictionary<string, BaselineEntry> _hostBaseline = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _fallbackResources = new(StringComparer.Ordinal);
    private Dictionary<string, string> _paletteSnapshot = new(StringComparer.Ordinal);
    private bool _hasPaletteSnapshot;
    private readonly List<(string PluginId, IStyle Style)> _injectedStyles = new();
    private readonly List<(string PluginId, IResourceProvider Dictionary)> _injectedDictionaries = new();
    private bool _disposed;
    private int _suspendDepth;

    /// <summary>
    /// Temporarily restores host baseline brushes and removes injected styles/dictionaries while
    /// security-sensitive UI (such as the plugin trust modal) is open, refcounted across overlapping modals.
    /// </summary>
    public void SetSuspended(bool suspended)
    {
        List<string> affectedKeys;
        List<IStyle> stylesSnapshot;
        List<IResourceProvider> dictsSnapshot;
        bool shouldSuspend;
        bool shouldResume;

        lock (_lock)
        {
            if (_disposed)
                return;

            var prev = _suspendDepth;
            if (suspended)
                _suspendDepth++;
            else if (_suspendDepth > 0)
                _suspendDepth--;

            shouldSuspend = prev == 0 && _suspendDepth == 1;
            shouldResume = prev == 1 && _suspendDepth == 0;
            if (!shouldSuspend && !shouldResume)
                return;

            affectedKeys = _brushOverrides
                .Select(e => e.Key)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            stylesSnapshot = _injectedStyles.Select(x => x.Style).ToList();
            dictsSnapshot = _injectedDictionaries.Select(x => x.Dictionary).ToList();
        }

        if (stylesSnapshot.Count > 0 || dictsSnapshot.Count > 0)
        {
            PluginUiDispatch.Run(() =>
            {
                var app = Application.Current;
                if (app == null)
                    return;

                if (shouldSuspend)
                {
                    foreach (var s in stylesSnapshot) app.Styles.Remove(s);
                    foreach (var d in dictsSnapshot) app.Resources.MergedDictionaries.Remove(d);
                }
                else
                {
                    lock (_lock)
                    {
                        if (_disposed || _suspendDepth > 0)
                            return;
                        foreach (var (_, s) in _injectedStyles)
                            if (!app.Styles.Contains(s)) app.Styles.Add(s);
                        foreach (var (_, d) in _injectedDictionaries)
                            if (!app.Resources.MergedDictionaries.Contains(d)) app.Resources.MergedDictionaries.Add(d);
                    }
                }
            });
        }

        foreach (var key in affectedKeys)
            ApplyEffectiveKey(key);
    }

    public PluginThemeAndStyleService()
    {
        ZenithTheme.ThemeApplied += OnHostThemeApplied;
        RefreshPaletteSnapshotIfUiThread();
    }

    public string CurrentAccentHex
    {
        get
        {
            lock (_lock)
            {
                var topAccent = FindTopOverrideLocked("AccentBrush");
                if (topAccent != null)
                    return topAccent.Hex;
            }
            return ZenithTheme.AccentHex;
        }
    }

    public IPluginThemeService CreateScopedService(string pluginId, PluginLifecycleScope? scope = null)
    {
        return new ScopedPluginThemeService(pluginId, this, scope);
    }

    public IReadOnlyDictionary<string, string> GetPaletteHexMap()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var app = Application.Current;

        if (app != null)
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                CollectAppPalette(app, result);
                lock (_lock)
                {
                    _paletteSnapshot = new Dictionary<string, string>(result, StringComparer.Ordinal);
                    _hasPaletteSnapshot = true;
                }
            }
            else
            {
                bool hasSnap;
                lock (_lock)
                {
                    hasSnap = _hasPaletteSnapshot;
                    if (hasSnap)
                    {
                        foreach (var kv in _paletteSnapshot)
                            result[kv.Key] = kv.Value;
                    }
                }

                if (!hasSnap)
                {
                    PluginUiDispatch.Invoke(() => CollectAppPalette(app, result));
                    lock (_lock)
                    {
                        _paletteSnapshot = new Dictionary<string, string>(result, StringComparer.Ordinal);
                        _hasPaletteSnapshot = true;
                    }
                }
            }
        }

        lock (_lock)
        {
            foreach (var kv in _fallbackResources)
                result[kv.Key] = kv.Value;

            foreach (var entry in _brushOverrides)
                result[entry.Key] = entry.Hex;
        }

        return result;
    }

    public string? GetBrushHex(string resourceKey)
    {
        if (string.IsNullOrWhiteSpace(resourceKey))
            return null;

        var key = resourceKey.Trim();

        lock (_lock)
        {
            var top = FindTopOverrideLocked(key);
            if (top != null)
                return top.Hex;

            if (_fallbackResources.TryGetValue(key, out var fallbackHex))
                return fallbackHex;
        }

        var app = Application.Current;
        if (app == null)
            return null;

        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            return ResolveBrushHexOnUiThread(app, key);

        lock (_lock)
        {
            if (_hasPaletteSnapshot)
                return _paletteSnapshot.TryGetValue(key, out var snapHex) ? snapHex : null;
        }

        string? resolved = null;
        PluginUiDispatch.Invoke(() => resolved = ResolveBrushHexOnUiThread(app, key));
        return resolved;
    }

    private static void CollectAppPalette(Application app, Dictionary<string, string> target)
    {
        CollectResourceBrushes(app.Resources, target);
        foreach (var dict in app.Resources.MergedDictionaries)
            CollectResourceBrushes(dict, target);
    }

    private static string? ResolveBrushHexOnUiThread(Application app, string key)
    {
        if (app.Resources.TryGetValue(key, out var localVal) && TryFormatColor(localVal, out var hex))
            return hex;

        if (app.TryGetResource(key, app.ActualThemeVariant, out var inherited) && TryFormatColor(inherited, out var inheritedHex))
            return inheritedHex;

        return null;
    }

    private void RefreshPaletteSnapshotIfUiThread()
    {
        var app = Application.Current;
        if (app == null || !Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            return;

        var fresh = new Dictionary<string, string>(StringComparer.Ordinal);
        CollectAppPalette(app, fresh);
        lock (_lock)
        {
            _paletteSnapshot = fresh;
            _hasPaletteSnapshot = true;
        }
    }

    public bool SetBrush(string pluginId, string resourceKey, string hexColor)
    {
        if (string.IsNullOrWhiteSpace(pluginId) ||
            string.IsNullOrWhiteSpace(resourceKey) ||
            string.IsNullOrWhiteSpace(hexColor))
        {
            return false;
        }

        if (!TryParseColor(hexColor.Trim(), out var color))
            return false;

        var key = resourceKey.Trim();
        var canonicalHex = FormatColorHex(color);
        var brush = new ImmutableSolidColorBrush(color);

        lock (_lock)
        {
            if (_disposed)
                return false;

            // Remove existing entry for same plugin+key so the new override rises cleanly to top of stack
            _brushOverrides.RemoveAll(e =>
                e.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase) &&
                e.Key.Equals(key, StringComparison.Ordinal));

            _brushOverrides.Add(new BrushOverrideEntry
            {
                PluginId = pluginId,
                Key = key,
                Hex = canonicalHex,
                Brush = brush
            });
        }

        ApplyEffectiveKey(key);
        return true;
    }

    public void SetBrushes(string pluginId, IReadOnlyDictionary<string, string>? overrides)
    {
        if (string.IsNullOrWhiteSpace(pluginId) || overrides == null || overrides.Count == 0)
            return;

        foreach (var kv in overrides)
            SetBrush(pluginId, kv.Key, kv.Value);
    }

    public void ResetBrush(string pluginId, string resourceKey)
    {
        if (string.IsNullOrWhiteSpace(pluginId) || string.IsNullOrWhiteSpace(resourceKey))
            return;

        var key = resourceKey.Trim();
        bool removed;

        lock (_lock)
        {
            removed = _brushOverrides.RemoveAll(e =>
                e.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase) &&
                e.Key.Equals(key, StringComparison.Ordinal)) > 0;
        }

        if (removed)
            ApplyEffectiveKey(key);
    }

    public void ResetAllBrushes(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
            return;

        List<string> affectedKeys;
        lock (_lock)
        {
            affectedKeys = _brushOverrides
                .Where(e => e.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Key)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (affectedKeys.Count == 0)
                return;

            _brushOverrides.RemoveAll(e => e.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var key in affectedKeys)
            ApplyEffectiveKey(key);
    }

    public IDisposable InjectStyle(string pluginId, IStyle style, PluginLifecycleScope? scope = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(style);

        lock (_lock)
        {
            if (_disposed)
                return NoopDisposable.Instance;
            _injectedStyles.Add((pluginId, style));
        }

        PluginUiDispatch.Run(() =>
        {
            lock (_lock)
            {
                if (_suspendDepth > 0 || !_injectedStyles.Contains((pluginId, style)))
                    return;
            }
            var app = Application.Current;
            if (app != null && !app.Styles.Contains(style))
                app.Styles.Add(style);
        });

        var handle = new StyleRegistrationHandle(() => RemoveInjectedStyle(pluginId, style), scope);
        scope?.RegisterDisposable(handle);
        return handle;
    }

    public IDisposable InjectResourceDictionary(string pluginId, IResourceProvider dictionary, PluginLifecycleScope? scope = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(dictionary);

        lock (_lock)
        {
            if (_disposed)
                return NoopDisposable.Instance;
            _injectedDictionaries.Add((pluginId, dictionary));
        }

        PluginUiDispatch.Run(() =>
        {
            lock (_lock)
            {
                if (_suspendDepth > 0 || !_injectedDictionaries.Contains((pluginId, dictionary)))
                    return;
            }
            var app = Application.Current;
            if (app != null && !app.Resources.MergedDictionaries.Contains(dictionary))
                app.Resources.MergedDictionaries.Add(dictionary);
        });

        var handle = new StyleRegistrationHandle(() => RemoveInjectedDictionary(pluginId, dictionary), scope);
        scope?.RegisterDisposable(handle);
        return handle;
    }

    public void RevertPlugin(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
            return;

        List<IStyle> stylesToRemove;
        List<IResourceProvider> dictsToRemove;

        lock (_lock)
        {
            stylesToRemove = _injectedStyles
                .Where(x => x.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Style)
                .ToList();
            _injectedStyles.RemoveAll(x => x.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase));

            dictsToRemove = _injectedDictionaries
                .Where(x => x.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Dictionary)
                .ToList();
            _injectedDictionaries.RemoveAll(x => x.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase));
        }

        if (stylesToRemove.Count > 0 || dictsToRemove.Count > 0)
        {
            PluginUiDispatch.Run(() =>
            {
                var app = Application.Current;
                if (app == null)
                    return;

                foreach (var style in stylesToRemove)
                    app.Styles.Remove(style);

                foreach (var dict in dictsToRemove)
                    app.Resources.MergedDictionaries.Remove(dict);
            });
        }

        ResetAllBrushes(pluginId);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        ZenithTheme.ThemeApplied -= OnHostThemeApplied;

        List<string> pluginIds;
        lock (_lock)
        {
            pluginIds = _brushOverrides.Select(x => x.PluginId)
                .Concat(_injectedStyles.Select(x => x.PluginId))
                .Concat(_injectedDictionaries.Select(x => x.PluginId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        foreach (var id in pluginIds)
            RevertPlugin(id);
    }

    private void OnHostThemeApplied(string _)
    {
        List<BrushOverrideEntry> activeTops;
        lock (_lock)
        {
            if (_disposed)
                return;

            activeTops = _suspendDepth > 0 || _brushOverrides.Count == 0
                ? new List<BrushOverrideEntry>()
                : _brushOverrides
                    .GroupBy(e => e.Key, StringComparer.Ordinal)
                    .Select(g => g.Last())
                    .ToList();
        }

        PluginUiDispatch.Run(() =>
        {
            var app = Application.Current;
            if (app == null)
                return;

            var freshSnapshot = new Dictionary<string, string>(StringComparer.Ordinal);
            CollectAppPalette(app, freshSnapshot);
            lock (_lock)
            {
                _paletteSnapshot = freshSnapshot;
                _hasPaletteSnapshot = true;
            }

            foreach (var entry in activeTops)
            {
                // Refresh host baseline to the newly applied host theme before re-applying plugin overrides
                var hasLocal = app.Resources.TryGetValue(entry.Key, out var freshHostVal);
                lock (_lock)
                {
                    if (!ReferenceEquals(FindTopOverrideLocked(entry.Key), entry)) continue;
                    _hostBaseline[entry.Key] = new BaselineEntry
                    {
                        HasLocalValue = hasLocal,
                        LocalValue = freshHostVal
                    };
                }

                app.Resources[entry.Key] = entry.Brush;
            }
        });
    }

    private void ApplyEffectiveKey(string key)
    {
        BrushOverrideEntry? top;
        lock (_lock)
            top = _suspendDepth > 0 ? null : FindTopOverrideLocked(key);

        if (Application.Current == null)
        {
            lock (_lock)
            {
                if (top != null)
                    _fallbackResources[key] = top.Hex;
                else
                    _fallbackResources.Remove(key);
            }
            return;
        }

        PluginUiDispatch.Run(() =>
        {
            var app = Application.Current;
            if (app == null)
                return;

            lock (_lock)
            {
                top = _suspendDepth > 0 ? null : FindTopOverrideLocked(key);

                if (top != null)
                {
                    if (!_hostBaseline.ContainsKey(key))
                    {
                        var hasLocal = app.Resources.TryGetValue(key, out var existing);
                        _hostBaseline[key] = new BaselineEntry
                        {
                            HasLocalValue = hasLocal,
                            LocalValue = existing
                        };
                    }

                    app.Resources[key] = top.Brush;
                }
                else if (_hostBaseline.Remove(key, out var baseline))
                {
                    if (baseline.HasLocalValue)
                        app.Resources[key] = baseline.LocalValue;
                    else
                        app.Resources.Remove(key);
                }
            }
        });
    }

    private BrushOverrideEntry? FindTopOverrideLocked(string key)
    {
        for (int i = _brushOverrides.Count - 1; i >= 0; i--)
        {
            if (_brushOverrides[i].Key.Equals(key, StringComparison.Ordinal))
                return _brushOverrides[i];
        }
        return null;
    }

    private void RemoveInjectedStyle(string pluginId, IStyle style)
    {
        lock (_lock)
        {
            _injectedStyles.RemoveAll(x =>
                x.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase) &&
                ReferenceEquals(x.Style, style));
        }

        PluginUiDispatch.Run(() => Application.Current?.Styles.Remove(style));
    }

    private void RemoveInjectedDictionary(string pluginId, IResourceProvider dictionary)
    {
        lock (_lock)
        {
            _injectedDictionaries.RemoveAll(x =>
                x.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase) &&
                ReferenceEquals(x.Dictionary, dictionary));
        }

        PluginUiDispatch.Run(() => Application.Current?.Resources.MergedDictionaries.Remove(dictionary));
    }

    private static void CollectResourceBrushes(IResourceProvider provider, Dictionary<string, string> target)
    {
        if (provider is IResourceDictionary dict)
        {
            foreach (var merged in dict.MergedDictionaries)
                CollectResourceBrushes(merged, target);

            foreach (var kv in dict)
            {
                if (kv.Key is string keyStr && TryFormatColor(kv.Value, out var hex))
                    target[keyStr] = hex;
            }
        }
    }

    private static bool TryParseColor(string input, out Color color)
    {
        try
        {
            return Color.TryParse(input, out color);
        }
        catch
        {
            color = default;
            return false;
        }
    }

    private static bool TryFormatColor(object? value, out string hex)
    {
        switch (value)
        {
            case ISolidColorBrush brush:
                hex = FormatColorHex(brush.Color);
                return true;
            case Color c:
                hex = FormatColorHex(c);
                return true;
            default:
                hex = string.Empty;
                return false;
        }
    }

    private static string FormatColorHex(Color c) =>
        c.A == byte.MaxValue
            ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private sealed class StyleRegistrationHandle : IDisposable
    {
        private Action? _disposeAction;
        private readonly PluginLifecycleScope? _scope;

        public StyleRegistrationHandle(Action disposeAction, PluginLifecycleScope? scope)
        {
            _disposeAction = disposeAction;
            _scope = scope;
        }

        public void Dispose()
        {
            var remove = System.Threading.Interlocked.Exchange(ref _disposeAction, null);
            if (remove == null) return;

            _scope?.UnregisterDisposable(this);
            remove();
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class ScopedPluginThemeService : IPluginThemeService
    {
        private readonly string _pluginId;
        private readonly PluginThemeAndStyleService _inner;
        private readonly PluginLifecycleScope? _scope;

        public ScopedPluginThemeService(string pluginId, PluginThemeAndStyleService inner, PluginLifecycleScope? scope)
        {
            _pluginId = pluginId;
            _inner = inner;
            _scope = scope;
        }

        public string CurrentAccentHex => _inner.CurrentAccentHex;
        public IReadOnlyDictionary<string, string> GetPaletteHexMap() => _inner.GetPaletteHexMap();
        public string? GetBrushHex(string resourceKey) => _inner.GetBrushHex(resourceKey);
        public bool SetBrush(string resourceKey, string hexColor) => _scope?.IsRolledBack != true && _inner.SetBrush(_pluginId, resourceKey, hexColor);
        public void SetBrushes(IReadOnlyDictionary<string, string> overrides)
        {
            if (_scope?.IsRolledBack != true) _inner.SetBrushes(_pluginId, overrides);
        }
        public void ResetBrush(string resourceKey) => _inner.ResetBrush(_pluginId, resourceKey);
        public void ResetAllBrushes() => _inner.ResetAllBrushes(_pluginId);
        public IDisposable InjectStyle(IStyle style) => _inner.InjectStyle(_pluginId, style, _scope);
        public IDisposable InjectResourceDictionary(IResourceProvider dictionary) => _inner.InjectResourceDictionary(_pluginId, dictionary, _scope);
    }
}
