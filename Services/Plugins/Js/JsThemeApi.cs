using System;
using System.Collections.Generic;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Interop;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Js;

internal static class JsThemeApi
{
    public static void Attach(JsPluginInstance ctx, JsObject api)
    {
        var engine = ctx.Engine;
        var themeObj = new JsObject(engine);
        themeObj.Set("style", ctx.HostFn("style", (_, args) => ctx.Visuals.Register(JsPluginInstance.ArgAt(args, 0), true)));

        IPluginThemeService? ResolveTheme() => ctx.Host.GetService<IPluginThemeService>();

        themeObj.Set("getAccent", ctx.HostFn("getAccent", (_, _) =>
        {
            var theme = ResolveTheme();
            return new JsString(theme?.CurrentAccentHex ?? UI.Theming.ZenithTheme.AccentHex);
        }));

        themeObj.Set("getPalette", ctx.HostFn("getPalette", (_, _) =>
        {
            var paletteObj = new JsObject(engine);
            var theme = ResolveTheme();
            if (theme == null)
                return paletteObj;

            foreach (var kv in theme.GetPaletteHexMap())
                paletteObj.Set(kv.Key, kv.Value);

            return paletteObj;
        }));

        themeObj.Set("getBrush", ctx.HostFn("getBrush", (_, args) =>
        {
            var key = JsPluginInstance.ReadJsString(JsPluginInstance.ArgAt(args, 0));
            if (string.IsNullOrWhiteSpace(key))
                return JsValue.Null;

            var hex = ResolveTheme()?.GetBrushHex(key);
            return hex == null ? JsValue.Null : new JsString(hex);
        }));

        themeObj.Set("setBrush", ctx.HostFn("setBrush", (_, args) =>
        {
            var key = JsPluginInstance.ReadJsString(JsPluginInstance.ArgAt(args, 0));
            var hex = JsPluginInstance.ReadJsString(JsPluginInstance.ArgAt(args, 1));
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(hex))
                return JsBoolean.False;

            var ok = ResolveTheme()?.SetBrush(key, hex) ?? false;
            return JsPluginInstance.ToJsBool(ok);
        }));

        themeObj.Set("setBrushes", ctx.HostFn("setBrushes", (_, args) =>
        {
            var mapArg = JsPluginInstance.ArgAt(args, 0);
            var theme = ResolveTheme();
            if (theme == null || mapArg is not ObjectInstance mapObj)
                return JsValue.Undefined;

            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in mapObj.GetOwnProperties())
            {
                var key = prop.Key.AsString();
                var hex = JsPluginInstance.ReadJsString(prop.Value.Value);
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(hex))
                    dict[key] = hex;
            }

            if (dict.Count > 0)
                theme.SetBrushes(dict);

            return JsValue.Undefined;
        }));

        themeObj.Set("resetBrush", ctx.HostFn("resetBrush", (_, args) =>
        {
            var key = JsPluginInstance.ReadJsString(JsPluginInstance.ArgAt(args, 0));
            if (!string.IsNullOrWhiteSpace(key))
                ResolveTheme()?.ResetBrush(key);

            return JsValue.Undefined;
        }));

        themeObj.Set("resetAll", ctx.HostFn("resetAll", (_, _) =>
        {
            ResolveTheme()?.ResetAllBrushes();
            return JsValue.Undefined;
        }));

        api.Set("theme", themeObj);
    }
}
