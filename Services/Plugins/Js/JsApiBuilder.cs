using Jint;
using Jint.Native;
using Jint.Runtime.Interop;

namespace ZenithLauncher.Services.Plugins.Js;

internal static class JsApiBuilder
{
    public static JsObject Build(JsPluginInstance ctx)
    {
        var engine = ctx.Engine;
        var api = new JsObject(engine);

        JsUiAndEventsApi.Attach(ctx, api);
        JsExchangeApi.Attach(ctx, api);
        JsThemeApi.Attach(ctx, api);
        AttachConfigApi(ctx, api);
        JsProfilesAndLaunchApi.Attach(ctx, api);
        JsCatalogAndJavaApi.Attach(ctx, api);
        JsAiCrashApi.Attach(ctx, api);
        api.Set("timers", ctx.Timers.BuildApiObject());
        api.Set("minecraft", JsTimersAndPingApi.BuildMinecraftApiObject(ctx));
        AttachLogApi(ctx, api);
        JsFsAndHttpApi.Attach(ctx, api);

        return api;
    }

    private static void AttachConfigApi(JsPluginInstance ctx, JsObject api)
    {
        var configObj = new JsObject(ctx.Engine);
        configObj.Set("get", ctx.HostFn("get", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var key = arg0.IsString() ? arg0.AsString() : string.Empty;
            if (string.IsNullOrWhiteSpace(key))
                return JsValue.Undefined;

            if (ctx.ConfigData.TryGetValue(key, out var elem))
                return ctx.JsonElementToJsValue(elem);

            return args.Length > 1 ? JsPluginInstance.ArgAt(args, 1) : JsValue.Undefined;
        }));
        configObj.Set("set", ctx.HostFn("set", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var key = arg0.IsString() ? arg0.AsString() : string.Empty;
            if (string.IsNullOrWhiteSpace(key))
                return JsValue.Undefined;

            var elem = ctx.JsValueToJsonElement(JsPluginInstance.ArgAt(args, 1));
            ctx.ConfigData[key] = elem;
            if (ctx.Host is PluginScopedHost or PluginHostBridge)
                PluginHostFsOperations.UpdatePluginConfigKey(ctx.Manifest.Id, key, elem);
            else
                ctx.Host.SavePluginConfig(ctx.Manifest.Id, ctx.ConfigData);
            ctx.Host.NotifyConfigUpdated(ctx.Manifest.Id, key, elem);
            return JsValue.Undefined;
        }));
        configObj.Set("getAll", ctx.HostFn("getAll", (_, _) =>
        {
            var all = new JsObject(ctx.Engine);
            foreach (var kv in ctx.ConfigData)
                all.Set(kv.Key, ctx.JsonElementToJsValue(kv.Value));
            return all;
        }));
        api.Set("config", configObj);
    }

    private static void AttachLogApi(JsPluginInstance ctx, JsObject api)
    {
        var engine = ctx.Engine;
        var logObj = new JsObject(engine);
        logObj.Set("info", new ClrFunction(engine, "info", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            ctx.Host.LogInfo(ctx.Manifest.Id, JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString());
            return JsValue.Undefined;
        }));
        logObj.Set("warn", new ClrFunction(engine, "warn", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            ctx.Host.LogWarn(ctx.Manifest.Id, JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString());
            return JsValue.Undefined;
        }));
        logObj.Set("error", new ClrFunction(engine, "error", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            ctx.Host.LogError(ctx.Manifest.Id, JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString());
            return JsValue.Undefined;
        }));
        api.Set("log", logObj);
    }
}
