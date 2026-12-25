using System;
using System.Collections.Generic;
using Jint;
using Jint.Native;
using Jint.Native.Object;

namespace ZenithLauncher.Services.Plugins.Js;

internal static class JsAiCrashApi
{
    public static void Attach(JsPluginInstance ctx, JsObject api)
    {
        if (ctx.Host.Services.GetService(typeof(AiCrashDoctorService)) is not AiCrashDoctorService aiService)
            return;

        var engine = ctx.Engine;
        var obj = new JsObject(engine);

        obj.Set("getConsent", ctx.HostFn("getConsent", (_, _) =>
        {
            var (asked, enabled) = aiService.GetConsentState();
            var res = new JsObject(engine);
            res.Set("asked", JsPluginInstance.ToJsBool(asked));
            res.Set("enabled", JsPluginInstance.ToJsBool(enabled));
            return res;
        }));

        obj.Set("setConsent", ctx.HostFn("setConsent", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            bool enabled = !JsPluginInstance.IsNullOrUndef(arg0) && Jint.Runtime.TypeConverter.ToBoolean(arg0);
            aiService.SetConsent(enabled);
            return JsValue.Undefined;
        }));

        obj.Set("getCachedAvailable", ctx.HostFn("getCachedAvailable", (_, _) =>
        {
            var cached = aiService.GetCachedAvailable();
            return cached.HasValue ? JsPluginInstance.ToJsBool(cached.Value) : JsValue.Null;
        }));

        obj.Set("checkStatus", ctx.HostFn("checkStatus", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            bool forceRefresh = !JsPluginInstance.IsNullOrUndef(arg0) && Jint.Runtime.TypeConverter.ToBoolean(arg0);
            return ctx.RunJsPromise(
                () => aiService.CheckStatusAsync(forceRefresh, ctx.Host.LifetimeToken),
                available => JsPluginInstance.ToJsBool(available));
        }));

        obj.Set("diagnose", ctx.HostFn("diagnose", (_, args) =>
        {
            var reqObj = JsPluginInstance.ArgAt(args, 0) as ObjectInstance;
            var request = ParseJsRequest(reqObj);
            return ctx.RunJsPromise(
                () => aiService.DiagnoseAsync(request, ctx.Host.LifetimeToken),
                result => ToJsDiagnosisResult(ctx, result));
        }));

        api.Set("ai", obj);
    }

    private static AiCrashDiagnosisRequest ParseJsRequest(ObjectInstance? reqObj)
    {
        if (reqObj == null)
        {
            return new AiCrashDiagnosisRequest(null, null, null, null, null, null, null, null, null, null, null);
        }

        string? locale = JsPluginInstance.ReadJsString(reqObj.Get("locale"));
        string? mcVersion = JsPluginInstance.ReadJsString(reqObj.Get("minecraftVersion"));
        string? loader = JsPluginInstance.ReadJsString(reqObj.Get("loader"));
        string? loaderVersion = JsPluginInstance.ReadJsString(reqObj.Get("loaderVersion"));
        int? javaMajor = ReadOptionalInt(reqObj.Get("javaMajor"));
        int? ramMb = ReadOptionalInt(reqObj.Get("ramMb"));
        int? exitCode = ReadOptionalInt(reqObj.Get("exitCode"));
        string? signalName = JsPluginInstance.ReadJsString(reqObj.Get("signalName"));
        string? crashSummary = JsPluginInstance.ReadJsString(reqObj.Get("crashSummary"));
        string? logTail = JsPluginInstance.ReadJsString(reqObj.Get("logTail"));

        List<AiCrashModEntry>? mods = null;
        var modsVal = reqObj.Get("mods");
        if (modsVal.IsArray())
        {
            mods = new List<AiCrashModEntry>();
            foreach (var item in modsVal.AsArray())
            {
                if (mods.Count >= AiCrashDoctorService.MaxModEntries)
                    break;
                if (item.IsString())
                {
                    mods.Add(new AiCrashModEntry(null, item.AsString(), null, true));
                }
                else if (item is ObjectInstance modObj)
                {
                    var enabledVal = modObj.Get("enabled");
                    bool enabled = JsPluginInstance.IsNullOrUndef(enabledVal) || enabledVal.AsBoolean();
                    mods.Add(new AiCrashModEntry(
                        JsPluginInstance.ReadJsString(modObj.Get("id")),
                        JsPluginInstance.ReadJsString(modObj.Get("name")),
                        JsPluginInstance.ReadJsString(modObj.Get("version")),
                        enabled));
                }
            }
        }

        return new AiCrashDiagnosisRequest(
            locale,
            mcVersion,
            loader,
            loaderVersion,
            javaMajor,
            ramMb,
            exitCode,
            signalName,
            crashSummary,
            logTail,
            mods);
    }

    private static int? ReadOptionalInt(JsValue value)
    {
        if (JsPluginInstance.IsNullOrUndef(value) || !value.IsNumber())
            return null;
        double raw = value.AsNumber();
        if (double.IsNaN(raw) || double.IsInfinity(raw))
            return null;
        return (int)Math.Truncate(raw);
    }

    private static JsObject ToJsDiagnosisResult(JsPluginInstance ctx, AiCrashDiagnosisResult result)
    {
        var engine = ctx.Engine;
        var obj = new JsObject(engine);
        obj.Set("available", JsPluginInstance.ToJsBool(result.Available));
        obj.Set("success", JsPluginInstance.ToJsBool(result.Success));
        if (!string.IsNullOrEmpty(result.Error))
            obj.Set("error", result.Error);

        if (result.Diagnosis == null)
        {
            obj.Set("diagnosis", JsValue.Null);
            return obj;
        }

        var diagObj = new JsObject(engine);
        diagObj.Set("summary", result.Diagnosis.Summary);
        diagObj.Set("confidence", result.Diagnosis.Confidence);

        var actionList = new List<JsValue>(result.Diagnosis.Actions.Count);
        foreach (var act in result.Diagnosis.Actions)
        {
            var actObj = new JsObject(engine);
            actObj.Set("type", act.Type);
            if (!string.IsNullOrEmpty(act.ModId)) actObj.Set("modId", act.ModId);
            if (!string.IsNullOrEmpty(act.VersionRange)) actObj.Set("versionRange", act.VersionRange);
            if (!string.IsNullOrEmpty(act.Loader)) actObj.Set("loader", act.Loader);
            if (!string.IsNullOrEmpty(act.MinVersion)) actObj.Set("minVersion", act.MinVersion);
            if (act.JavaMajor.HasValue) actObj.Set("javaMajor", act.JavaMajor.Value);
            if (act.RamMb.HasValue) actObj.Set("ramMb", act.RamMb.Value);
            if (!string.IsNullOrEmpty(act.Label)) actObj.Set("label", act.Label);
            if (!string.IsNullOrEmpty(act.Reason)) actObj.Set("reason", act.Reason);
            actionList.Add(actObj);
        }

        diagObj.Set("actions", new JsArray(engine, actionList.ToArray()));
        obj.Set("diagnosis", diagObj);
        return obj;
    }
}
