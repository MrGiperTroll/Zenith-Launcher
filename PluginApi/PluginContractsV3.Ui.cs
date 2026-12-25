using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace ZenithLauncher.PluginApi;

/// <summary>Builds host-owned controls. Keep plugin types out of the Avalonia visual tree.</summary>
public interface IPluginUiBuilderService
{
    IPluginUiView Create(Action<PluginUiBuilder> build);
    IDataTemplate Template(Action<PluginUiBuilder, string> build);
}

public interface IPluginUiView : IDisposable
{
    Control Root { get; }
    void Update(Action<PluginUiBuilder> build);
}

public sealed class PluginUiBuilder
{
    internal sealed record Node(string Type, string Text = "", string Title = "", string Label = "", string Id = "",
        string Subtitle = "", string Style = "sub", string Tone = "neutral", bool Muted = false, bool Enabled = true,
        bool Checked = false, double Value = 0, double Maximum = 100, bool Indeterminate = false, string Placeholder = "",
        string[]? Options = null, Action? Click = null, Action<object?>? Change = null, Node[]? Children = null,
        bool Wrap = true, double Spacing = 8);

    internal readonly List<Node> Nodes = [];
    internal PluginUiBuilder() { }

    private PluginUiBuilder Add(Node node)
    {
        Nodes.Add(node);
        return this;
    }

    private static Node[] Children(Action<PluginUiBuilder> build)
    {
        var child = new PluginUiBuilder();
        build(child);
        return child.Nodes.ToArray();
    }

    public PluginUiBuilder Heading(string text, string subtitle = "") => Add(new("heading", text, Subtitle: subtitle));
    public PluginUiBuilder Text(string text, bool muted = false) => Add(new("text", text, Muted: muted));
    public PluginUiBuilder Badge(string text, string tone = "neutral") => Add(new("badge", text, Tone: tone));
    public PluginUiBuilder Callout(string title, string text, string tone = "neutral") => Add(new("callout", text, title, Tone: tone));
    public PluginUiBuilder Code(string text, string title = "") => Add(new("code", text, title));
    public PluginUiBuilder Divider() => Add(new("divider"));
    public PluginUiBuilder Card(string title, Action<PluginUiBuilder> build) => Add(new("card", Title: title, Children: Children(build)));
    public PluginUiBuilder Row(Action<PluginUiBuilder> build, bool wrap = true, double spacing = 8) =>
        Add(new("row", Children: Children(build), Wrap: wrap, Spacing: spacing));

    /// <summary>Expand a data template immediately. Items are never assigned to an Avalonia DataContext.</summary>
    public PluginUiBuilder Each<T>(IEnumerable<T> items, Action<PluginUiBuilder, T> template)
    {
        foreach (var item in items) template(this, item);
        return this;
    }

    public PluginUiBuilder Button(string text, Action click, string style = "sub", bool enabled = true) =>
        Add(new("button", text, Style: style, Enabled: enabled, Click: click));
    public PluginUiBuilder Input(string id, string label, string value, Action<string> change, string placeholder = "", bool enabled = true) =>
        Add(new("input", value, Label: label, Id: id, Enabled: enabled, Placeholder: placeholder, Change: v => change((string)v!)));
    public PluginUiBuilder Toggle(string label, bool value, Action<bool> change, string subtitle = "", bool enabled = true) =>
        Add(new("toggle", Label: label, Checked: value, Subtitle: subtitle, Enabled: enabled, Change: v => change(v is true)));
    public PluginUiBuilder Select(string label, IEnumerable<string> options, string value, Action<string> change, bool enabled = true) =>
        Add(new("select", value, Label: label, Options: options.ToArray(), Enabled: enabled, Change: v => change((string)v!)));
    public PluginUiBuilder Progress(string label, double value, double maximum = 100, bool indeterminate = false) =>
        Add(new("progress", Label: label, Value: value, Maximum: maximum, Indeterminate: indeterminate));
}

public struct PluginColliderSnapshot
{
    public int RuntimeId;
    public string PageKey;
    public string SurfaceId;
    public float Left;
    public float Top;
    public float Right;
    public float Bottom;
    public float ClipLeft;
    public float ClipTop;
    public float ClipRight;
    public float ClipBottom;
    public float CornerRadiusLeft;
    public float CornerRadiusRight;
    public float ScrollOffsetX;
    public float ScrollOffsetY;
    public bool IsVisible;
    public bool IsScopeActive;
    public bool HasClipRect;
}

/// <summary>Exposes host-annotated layout collider snapshots and workspace lifecycle cues for overlay plugins.</summary>
public interface ISnowColliderService
{
    string AppDataDir { get; }
    bool IsCollectionActive { get; set; }
    string ActivePageKey { get; }
    bool IsModalOccluded { get; }
    event Action? LayoutDirty;
    event Action<string>? ActivePageChanged;
    event Action? FlushRequested;
    void CollectSnapshots(Avalonia.Visual overlayRoot, List<PluginColliderSnapshot> output);
}
