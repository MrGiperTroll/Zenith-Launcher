using Avalonia.Controls;

namespace ZenithLauncher.PluginApi;

public sealed record PluginRoute(string Path, IReadOnlyDictionary<string, string> Parameters);

public sealed record PluginNavigation(PluginRoute From, PluginRoute To);

public sealed class BeforeNavigateContext(PluginRoute from, PluginRoute to)
{
    public PluginRoute From { get; } = from;
    public PluginRoute To { get; } = to;
    public bool Cancel { get; set; }
    public string? RedirectTo { get; set; }
}

public interface IPluginNavigationService
{
    PluginRoute Current { get; }
    bool Navigate(string link);
    IDisposable RegisterRoute(string path, string title, Func<PluginRoute, Control> factory);
    IDisposable OnBeforeNavigate(Action<BeforeNavigateContext> handler, int order = 100);
    IDisposable OnAfterNavigate(Action<PluginNavigation> handler, int order = 100);
}

public interface IPluginSurfaceService
{
    IDisposable RegisterInterceptor(string target, Action<SurfacePatchContext> intercept, int order = 100);
}

public sealed class SurfacePatchContext(string target, Control original, Control current, object? dataContext,
    Action<Action> onRevert)
{
    public string Target { get; } = target;
    public Control OriginalControl { get; } = original;
    public Control CurrentControl { get; private set; } = current;
    public object? DataContext { get; } = dataContext;

    public void OnRevert(Action cleanup) => onRevert(cleanup ?? throw new ArgumentNullException(nameof(cleanup)));

    public void ReplaceContent(Control content) => CurrentControl = content ?? throw new ArgumentNullException(nameof(content));

    public void WrapContent(Func<Control, Control> wrapper)
    {
        // Keep the detach point under host control even for custom parents.
        var slot = new Border { Child = CurrentControl };
        OnRevert(() => slot.Child = null);
        ReplaceContent(wrapper(slot));
    }

    public void AddOverlay(Control overlay) => WrapContent(child => new Panel { Children = { child, overlay } });
}
