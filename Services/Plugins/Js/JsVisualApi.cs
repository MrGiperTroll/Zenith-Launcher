using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Jint.Native;
using Jint.Native.Object;
using ZenithLauncher.PluginApi;
using static ZenithLauncher.Services.Plugins.Js.JsPluginInstance;

namespace ZenithLauncher.Services.Plugins.Js;

// Compile a small, data-only rule once. Realization, recycling and undo never enter Jint.
internal sealed class JsVisualApi(JsPluginInstance ctx)
{
    private int _count;

    public JsValue Register(JsValue options, bool styleOnly)
    {
        if (options is not ObjectInstance obj || _count >= 64) throw new ArgumentException("Expected a rule (limit 64).");
        string? Field(string key, int max = 80)
        {
            var value = obj.Get(key);
            if (IsNullOrUndef(value)) return null;
            var text = ReadJsString(value);
            return text is { Length: > 0 } && text.Length <= max ? text : throw new ArgumentException(key);
        }
        string? Token(string key)
        {
            var token = Field(key);
            if (token != null && (!token.All(char.IsAsciiLetterOrDigit) || !token.Contains("Brush", StringComparison.Ordinal)))
                throw new ArgumentException(key);
            return token;
        }

        LauncherScreenId? screen = null;
        if (Field("screen") is { } target)
        {
            if (!Enum.TryParse<LauncherScreenId>(target, true, out var id) || !Enum.IsDefined(id))
                throw new ArgumentException("screen");
            screen = id;
        }
        var name = Field("name");
        var type = Field("type") switch
        {
            "Button" => typeof(Button), "TextBlock" => typeof(TextBlock), "Border" => typeof(Border),
            "Panel" => typeof(Panel), "StackPanel" => typeof(StackPanel), "Grid" => typeof(Grid),
            "ListBoxItem" => typeof(ListBoxItem), "TextBox" => typeof(TextBox),
            null when name != null => null, _ => throw new ArgumentException("type")
        };
        var matchClass = Field("class");
        var add = Field("addClass");
        if (add != null && !add.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) throw new ArgumentException("addClass");
        var fg = Token("foreground");
        var bg = Token("background");
        var label = styleOnly ? null : Field("appendText", 512);
        if (label != null && name == null) throw new ArgumentException("appendText requires a named panel.");
        if (add == null && fg == null && bg == null && label == null) throw new ArgumentException("Empty rule.");
        var registration = ctx.Host.GetRequiredService<IPluginUiPatchService>().RegisterVisualPatch(new()
        {
            Id = Field("id") ?? "js", TargetScreen = screen, ElementName = name, TargetType = type,
            Predicate = c => matchClass == null || c.Classes.Contains(matchClass),
            Apply = patch =>
            {
                var node = patch.Target;
                if (add != null) patch.AddClass(node, add);
                void Bind(AvaloniaProperty property, string token) => patch.OnRevert(
                    node.Bind(property, node.GetResourceObservable(token), BindingPriority.Animation).Dispose);
                if (fg != null && node is TextBlock or TemplatedControl) Bind(TextBlock.ForegroundProperty, fg);
                if (bg != null && node is TextBlock or TemplatedControl or Border or Panel) Bind(Border.BackgroundProperty, bg);
                if (label != null && node is Panel panel && !panel.IsItemsHost)
                {
                    var text = new TextBlock { Text = label, IsHitTestVisible = false };
                    text[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");
                    text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(fg ?? "TextPrimaryBrush");
                    patch.AddChild(panel, text);
                }
            }
        });
        _count++;
        var handle = new JsObject(ctx.Engine);
        handle.Set("remove", ctx.HostFn("remove", (_, _) =>
        {
            if (registration != null) { registration.Dispose(); registration = null; _count--; }
            return JsValue.Undefined;
        }));
        return handle;
    }
}
