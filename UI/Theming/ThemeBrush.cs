using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ZenithLauncher.UI.Theming;

// Converters cannot return DynamicResourceExtension as an IBrush. Share one live
// color binding per application and token, without retaining any control or card.
internal static class ThemeBrush
{
    private static readonly ConditionalWeakTable<Application, Dictionary<string, SolidColorBrush>> Cache = new();

    public static IBrush Get(string key)
    {
        if (Application.Current is not { } app) return Brushes.Transparent;
        var brushes = Cache.GetOrCreateValue(app);
        if (brushes.TryGetValue(key, out var existing)) return existing;
        var brush = new SolidColorBrush();
        brush.Bind(SolidColorBrush.ColorProperty, app.GetResourceObservable(key,
            value => value is ISolidColorBrush source ? source.Color : AvaloniaProperty.UnsetValue));
        brushes.Add(key, brush);
        return brush;
    }
}
