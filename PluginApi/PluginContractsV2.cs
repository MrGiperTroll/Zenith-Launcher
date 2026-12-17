using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

namespace ZenithLauncher.PluginApi;

internal sealed class EmptyPluginServiceProvider : IServiceProvider
{
    public static readonly EmptyPluginServiceProvider Instance = new();
    public object? GetService(Type serviceType) => null;
}

public static class PluginHostExtensions
{
    public static T? GetService<T>(this IPluginHost host) where T : class
    {
        ArgumentNullException.ThrowIfNull(host);
        return host.Services.GetService(typeof(T)) as T;
    }

    public static T GetRequiredService<T>(this IPluginHost host) where T : class
    {
        return host.GetService<T>()
            ?? throw new InvalidOperationException($"Plugin host service '{typeof(T).FullName}' is not registered.");
    }
}

public enum PluginModalClosedBy
{
    Action,
    CloseButton,
    Backdrop,
    Escape,
    PluginCall,
    PluginUnloaded,
    Cancelled
}

public sealed class PluginModalActionDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string Style { get; init; } = "sub";
    public bool IsEnabled { get; init; } = true;
    public bool ClosesModal { get; init; } = true;
    public string Align { get; init; } = "right";
    public Func<IPluginModalHandle, Task>? OnClick { get; init; }
}

public sealed class PluginNativeModalRequest
{
    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public double Width { get; init; } = 540;
    public double MaxHeight { get; init; } = 640;
    public bool ShowCloseButton { get; init; } = true;
    public bool CloseOnBackdrop { get; init; } = true;
    public bool CloseOnEscape { get; init; } = true;
    public bool FixedHeight { get; init; }
    public bool DisableOuterScroll { get; init; }
    public Func<IPluginModalHandle, Control?> ContentFactory { get; init; } = static _ => null;
    public IReadOnlyList<PluginModalActionDescriptor> Actions { get; init; } = Array.Empty<PluginModalActionDescriptor>();
}

public sealed class PluginModalResult
{
    public string? ActionId { get; init; }
    public PluginModalClosedBy ClosedBy { get; init; }
    public object? Payload { get; init; }
    public bool IsCancelled => ClosedBy is PluginModalClosedBy.CloseButton
        or PluginModalClosedBy.Backdrop
        or PluginModalClosedBy.Escape
        or PluginModalClosedBy.PluginUnloaded
        or PluginModalClosedBy.Cancelled;
}

public interface IPluginModalHandle
{
    string ModalId { get; }
    CancellationToken CancellationToken { get; }
    void UpdateHeader(string? title, string? subtitle = null);
    void UpdateSize(double? width = null, double? maxHeight = null);
    void SetCanClose(bool canClose);
    void UpdateActions(IReadOnlyList<PluginModalActionDescriptor> actions);
    void Close(string? actionId = null, object? payload = null);
}

public interface IPluginModalService
{
    Task<PluginModalResult> ShowModalControlAsync(PluginNativeModalRequest request, CancellationToken ct = default);
    void CloseAllForPlugin();
}

public interface IPluginThemeService
{
    string CurrentAccentHex { get; }
    IReadOnlyDictionary<string, string> GetPaletteHexMap();
    string? GetBrushHex(string resourceKey);
    bool SetBrush(string resourceKey, string hexColor);
    void SetBrushes(IReadOnlyDictionary<string, string> overrides);
    void ResetBrush(string resourceKey);
    void ResetAllBrushes();
    IDisposable InjectStyle(IStyle style);
    IDisposable InjectResourceDictionary(IResourceProvider dictionary);
}

public enum LauncherScreenId
{
    MainWindow,
    Sidebar,
    BottomLaunchBar,
    Profiles,
    Modpacks,
    EditInstance,
    [Obsolete("Unified into LauncherScreenId.Modpacks")]
    ContentBrowser,
    Settings,
    ServerManager,
    Accounts,
    CreateProfile,
    PluginPage = 12 // 11 reserved for the retired local server screen.
}

public sealed class ScreenPatchContext
{
    private readonly Func<Control, Control> _wrapHost;

    public ScreenPatchContext(
        LauncherScreenId screenId,
        Control originalControl,
        object? dataContext,
        Func<Control, Control>? wrapHost = null)
    {
        ScreenId = screenId;
        OriginalControl = originalControl;
        CurrentControl = originalControl;
        DataContext = dataContext;
        _wrapHost = wrapHost ?? (c => c);
    }

    public LauncherScreenId ScreenId { get; }
    public Control OriginalControl { get; }
    public Control CurrentControl { get; private set; }
    public object? DataContext { get; }

    public void ReplaceContent(Control replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        CurrentControl = replacement;
    }

    public void WrapContent(Func<Control, Control> wrapperFactory)
    {
        ArgumentNullException.ThrowIfNull(wrapperFactory);
        var wrapped = wrapperFactory(CurrentControl);
        if (wrapped != null)
            CurrentControl = _wrapHost(wrapped);
    }
}

public interface IScreenInterceptor
{
    LauncherScreenId TargetScreen { get; }
    int Order => 100;
    void Intercept(ScreenPatchContext context);
}

public sealed class VisualPatchContext
{
    private readonly List<Action> _revertActions = new();

    public VisualPatchContext(LauncherScreenId screenId, Control target)
    {
        ScreenId = screenId;
        Target = target ?? throw new ArgumentNullException(nameof(target));
    }

    public LauncherScreenId ScreenId { get; }
    public Control Target { get; }

    public void SetProperty<T>(AvaloniaProperty<T> property, T value)
    {
        ArgumentNullException.ThrowIfNull(property);
        // A temporary layer keeps the host binding alive, including updates during the patch.
        if (property is StyledProperty<T> styled)
        {
            var layer = Target.SetValue(styled, value, Avalonia.Data.BindingPriority.Animation);
            if (layer != null) OnRevert(layer.Dispose);
            return;
        }
        var hadLocal = Target.IsSet(property);
        var prevValue = hadLocal ? Target.GetValue(property) : default;
        Target.SetValue(property, value);
        _revertActions.Add(() =>
        {
            if (hadLocal)
                Target.SetValue(property, prevValue);
            else
                Target.ClearValue(property);
        });
    }

    public void InsertChild(Panel panel, int index, Control child)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(child);
        var clamped = Math.Clamp(index, 0, panel.Children.Count);
        panel.Children.Insert(clamped, child);
        InsertedChildren.Add(child);
        _revertActions.Add(() => panel.Children.Remove(child));
    }

    public void AddChild(Panel panel, Control child)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(child);
        InsertChild(panel, panel.Children.Count, child);
    }

    internal List<Control> InsertedChildren { get; } = [];

    public void AddClass(Control control, string className)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (string.IsNullOrWhiteSpace(className))
            return;

        if (!control.Classes.Contains(className))
        {
            control.Classes.Add(className);
            _revertActions.Add(() => control.Classes.Remove(className));
        }
    }

    public void OnRevert(Action revertAction)
    {
        ArgumentNullException.ThrowIfNull(revertAction);
        _revertActions.Add(revertAction);
    }

    public IReadOnlyList<Action> DrainRevertActions()
    {
        var copy = _revertActions.ToArray();
        _revertActions.Clear();
        return copy;
    }
}

public sealed class VisualPatchDescriptor
{
    public string Id { get; init; } = string.Empty;
    public LauncherScreenId? TargetScreen { get; init; }
    public string? ElementName { get; init; }
    public Type? TargetType { get; init; }
    public Func<Control, bool>? Predicate { get; init; }
    public Action<VisualPatchContext> Apply { get; init; } = static _ => { };
}

public interface IPluginUiPatchService
{
    IDisposable RegisterScreenInterceptor(IScreenInterceptor interceptor);
    IDisposable RegisterScreenInterceptor(LauncherScreenId screenId, Action<ScreenPatchContext> intercept, int order = 100);
    IDisposable RegisterVisualPatch(VisualPatchDescriptor descriptor);
}
