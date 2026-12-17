using System;
using System.Collections.Generic;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Js;

internal static class JsCatalogAndJavaApi
{
    public static void Attach(JsPluginInstance ctx, JsObject api)
    {
        api.Set("catalog", BuildCatalogObject(ctx));
        api.Set("java", BuildJavaObject(ctx));
    }

    private static JsObject BuildCatalogObject(JsPluginInstance ctx)
    {
        var engine = ctx.Engine;
        var obj = new JsObject(engine);

        obj.Set("identifyMod", ctx.HostFn("identifyMod", (_, args) =>
        {
            var fileArg = JsPluginInstance.ArgAt(args, 0);
            var filePath = JsPluginInstance.ReadJsString(fileArg) ?? string.Empty;
            var catalog = ctx.Host.GetRequiredService<IPluginCatalogService>();
            return ctx.RunJsPromise(
                () => catalog.IdentifyModAsync(filePath, ctx.Host.LifetimeToken),
                result => ToJsIdentifyResult(engine, result));
        }));

        obj.Set("identifyMods", ctx.HostFn("identifyMods", (_, args) =>
        {
            var pathsArg = JsPluginInstance.ArgAt(args, 0);
            var filePaths = new List<string>();
            if (pathsArg.IsArray())
            {
                foreach (var item in pathsArg.AsArray())
                {
                    var s = JsPluginInstance.ReadJsString(item);
                    if (!string.IsNullOrWhiteSpace(s))
                        filePaths.Add(s);
                }
            }

            var catalog = ctx.Host.GetRequiredService<IPluginCatalogService>();
            return ctx.RunJsPromise(
                () => catalog.IdentifyModsAsync(filePaths, ctx.Host.LifetimeToken),
                dict =>
                {
                    var mapObj = new JsObject(engine);
                    foreach (var (path, res) in dict)
                        mapObj.Set(path, ToJsIdentifyResult(engine, res));
                    return mapObj;
                });
        }));

        obj.Set("findCompatibleVersion", ctx.HostFn("findCompatibleVersion", (_, args) =>
        {
            var reqObj = JsPluginInstance.ArgAt(args, 0) as ObjectInstance;
            var request = reqObj == null
                ? new PluginCatalogFindRequest()
                : new PluginCatalogFindRequest
                {
                    ProjectId = JsPluginInstance.ReadJsString(reqObj.Get("projectId")),
                    ModId = JsPluginInstance.ReadJsString(reqObj.Get("modId")),
                    Query = JsPluginInstance.ReadJsString(reqObj.Get("query")),
                    Source = JsPluginInstance.ReadJsString(reqObj.Get("source")),
                    GameVersion = JsPluginInstance.ReadJsString(reqObj.Get("gameVersion")),
                    Loader = JsPluginInstance.ReadJsString(reqObj.Get("loader")),
                    FileNameHint = JsPluginInstance.ReadJsString(reqObj.Get("fileNameHint")),
                    RequesterFilePath = JsPluginInstance.ReadJsString(reqObj.Get("requesterFilePath")),
                    VersionRange = JsPluginInstance.ReadJsString(reqObj.Get("versionRange"))
                };

            var catalog = ctx.Host.GetRequiredService<IPluginCatalogService>();
            return ctx.RunJsPromise(
                () => catalog.FindCompatibleVersionAsync(request, ctx.Host.LifetimeToken),
                version => version == null ? JsValue.Null : ToJsVersionInfo(engine, version));
        }));

        obj.Set("installMod", ctx.HostFn("installMod", (_, args) =>
        {
            var reqArg = JsPluginInstance.ArgAt(args, 0);
            var cbArg = JsPluginInstance.ArgAt(args, 1);

            PluginCatalogInstallRequest request;
            JsValue onProgress = cbArg;
            if (reqArg is ObjectInstance reqObj)
            {
                if (JsPluginInstance.IsNullOrUndef(onProgress))
                    onProgress = reqObj.Get("onProgress");

                PluginCatalogVersionInfo? version = null;
                if (reqObj.Get("version") is ObjectInstance verObj)
                {
                    version = new PluginCatalogVersionInfo
                    {
                        Source = JsPluginInstance.ReadJsString(verObj.Get("source")) ?? string.Empty,
                        ProjectId = JsPluginInstance.ReadJsString(verObj.Get("projectId")) ?? string.Empty,
                        ProjectTitle = JsPluginInstance.ReadJsString(verObj.Get("projectTitle")) ?? string.Empty,
                        VersionId = JsPluginInstance.ReadJsString(verObj.Get("versionId")) ?? string.Empty,
                        VersionNumber = JsPluginInstance.ReadJsString(verObj.Get("versionNumber")) ?? string.Empty,
                        FileName = JsPluginInstance.ReadJsString(verObj.Get("fileName")) ?? string.Empty,
                        DownloadUrl = JsPluginInstance.ReadJsString(verObj.Get("downloadUrl")) ?? string.Empty,
                        FileSize = verObj.Get("fileSize").IsNumber() ? (long)verObj.Get("fileSize").AsNumber() : 0,
                        Sha512 = JsPluginInstance.ReadJsString(verObj.Get("sha512")),
                        Sha1 = JsPluginInstance.ReadJsString(verObj.Get("sha1"))
                    };
                }

                request = new PluginCatalogInstallRequest
                {
                    InstanceId = JsPluginInstance.ReadJsString(reqObj.Get("instanceId")) ?? string.Empty,
                    Version = version,
                    Source = JsPluginInstance.ReadJsString(reqObj.Get("source")),
                    ProjectId = JsPluginInstance.ReadJsString(reqObj.Get("projectId")),
                    VersionId = JsPluginInstance.ReadJsString(reqObj.Get("versionId")),
                    FileName = JsPluginInstance.ReadJsString(reqObj.Get("fileName")),
                    DownloadUrl = JsPluginInstance.ReadJsString(reqObj.Get("downloadUrl")),
                    ExpectedSha512 = JsPluginInstance.ReadJsString(reqObj.Get("expectedSha512")),
                    ExpectedSha1 = JsPluginInstance.ReadJsString(reqObj.Get("expectedSha1")),
                    ReplaceFileName = JsPluginInstance.ReadJsString(reqObj.Get("replaceFileName")),
                    ModId = JsPluginInstance.ReadJsString(reqObj.Get("modId")),
                    VersionRange = JsPluginInstance.ReadJsString(reqObj.Get("versionRange"))
                };
            }
            else
            {
                request = new PluginCatalogInstallRequest();
            }

            IProgress<double>? progress = JsPluginInstance.IsNullOrUndef(onProgress)
                ? null
                : new InlineProgress(p => ctx.DispatchJsCallbackAsync(onProgress, p));

            var catalog = ctx.Host.GetRequiredService<IPluginCatalogService>();
            return ctx.RunJsPromise(
                () => catalog.InstallModAsync(request, progress, ctx.Host.LifetimeToken),
                res => ToJsInstallResult(engine, res));
        }));

        obj.Set("findAndInstallCompatibleMod", ctx.HostFn("findAndInstallCompatibleMod", (_, args) =>
        {
            var reqObj = JsPluginInstance.ArgAt(args, 0) as ObjectInstance;
            var onProgress = JsPluginInstance.ArgAt(args, 1);

            string instanceId = string.Empty;
            string? replaceFileName = null;
            PluginCatalogFindRequest findRequest;
            if (reqObj != null)
            {
                instanceId = JsPluginInstance.ReadJsString(reqObj.Get("instanceId")) ?? string.Empty;
                replaceFileName = JsPluginInstance.ReadJsString(reqObj.Get("replaceFileName"));
                findRequest = new PluginCatalogFindRequest
                {
                    ProjectId = JsPluginInstance.ReadJsString(reqObj.Get("projectId")),
                    ModId = JsPluginInstance.ReadJsString(reqObj.Get("modId")),
                    Query = JsPluginInstance.ReadJsString(reqObj.Get("query")),
                    Source = JsPluginInstance.ReadJsString(reqObj.Get("source")),
                    GameVersion = JsPluginInstance.ReadJsString(reqObj.Get("gameVersion")),
                    Loader = JsPluginInstance.ReadJsString(reqObj.Get("loader")),
                    FileNameHint = JsPluginInstance.ReadJsString(reqObj.Get("fileNameHint")),
                    RequesterFilePath = JsPluginInstance.ReadJsString(reqObj.Get("requesterFilePath")),
                    VersionRange = JsPluginInstance.ReadJsString(reqObj.Get("versionRange"))
                };
            }
            else
            {
                findRequest = new PluginCatalogFindRequest();
            }

            IProgress<double>? progress = JsPluginInstance.IsNullOrUndef(onProgress)
                ? null
                : new InlineProgress(p => ctx.DispatchJsCallbackAsync(onProgress, p));

            var catalog = ctx.Host.GetRequiredService<IPluginCatalogService>();
            return ctx.RunJsPromise(
                () => catalog.FindAndInstallCompatibleModAsync(instanceId, findRequest, replaceFileName, progress, ctx.Host.LifetimeToken),
                res => ToJsInstallResult(engine, res));
        }));

        return obj;
    }

    private static JsObject BuildJavaObject(JsPluginInstance ctx)
    {
        var engine = ctx.Engine;
        var obj = new JsObject(engine);

        obj.Set("getRecommendedMajor", ctx.HostFn("getRecommendedMajor", (_, args) =>
        {
            var gameVersion = JsPluginInstance.ReadJsString(JsPluginInstance.ArgAt(args, 0));
            var java = ctx.Host.GetRequiredService<IPluginJavaService>();
            return new JsNumber(java.GetRecommendedMajor(gameVersion));
        }));

        obj.Set("listInstalled", ctx.HostFn("listInstalled", (_, _) =>
        {
            var java = ctx.Host.GetRequiredService<IPluginJavaService>();
            return ctx.RunJsPromise(
                () => java.ListInstalledAsync(ctx.Host.LifetimeToken),
                list =>
                {
                    var arr = new JsValue[list.Count];
                    for (int i = 0; i < list.Count; i++)
                    {
                        var item = list[i];
                        var entry = new JsObject(engine);
                        entry.Set("path", item.Path);
                        entry.Set("majorVersion", item.MajorVersion);
                        entry.Set("versionText", item.VersionText);
                        entry.Set("architecture", item.Architecture);
                        entry.Set("source", item.Source);
                        entry.Set("isValid", JsPluginInstance.ToJsBool(item.IsValid));
                        entry.Set("isVulnerable", JsPluginInstance.ToJsBool(item.IsVulnerable));
                        arr[i] = entry;
                    }
                    return new JsArray(engine, arr);
                });
        }));

        obj.Set("download", ctx.HostFn("download", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var cbArg = JsPluginInstance.ArgAt(args, 1);

            int major = 0;
            if (arg0.IsNumber())
                major = (int)arg0.AsNumber();
            else if (arg0 is ObjectInstance opts)
            {
                if (opts.Get("majorVersion").IsNumber())
                    major = (int)opts.Get("majorVersion").AsNumber();
                else if (opts.Get("major").IsNumber())
                    major = (int)opts.Get("major").AsNumber();
                if (JsPluginInstance.IsNullOrUndef(cbArg))
                    cbArg = opts.Get("onProgress");
            }

            IProgress<double>? progress = JsPluginInstance.IsNullOrUndef(cbArg)
                ? null
                : new InlineProgress(p => ctx.DispatchJsCallbackAsync(cbArg, p));

            var java = ctx.Host.GetRequiredService<IPluginJavaService>();
            return ctx.RunJsPromise(
                () => java.DownloadAdoptiumAsync(major, progress, ctx.Host.LifetimeToken),
                res =>
                {
                    var jsRes = new JsObject(engine);
                    jsRes.Set("success", JsPluginInstance.ToJsBool(res.Success));
                    jsRes.Set("majorVersion", res.MajorVersion);
                    jsRes.Set("javaPath", res.JavaPath == null ? JsValue.Null : new JsString(res.JavaPath));
                    jsRes.Set("error", res.Error == null ? JsValue.Null : new JsString(res.Error));
                    return jsRes;
                });
        }));

        return obj;
    }

    private static JsObject ToJsIdentifyResult(Engine engine, PluginCatalogIdentifyResult r)
    {
        var obj = new JsObject(engine);
        obj.Set("found", JsPluginInstance.ToJsBool(r.Found));
        obj.Set("filePath", r.FilePath);
        obj.Set("fileName", r.FileName);
        obj.Set("sha1", r.Sha1);
        obj.Set("sha512", r.Sha512);
        obj.Set("source", r.Source);
        obj.Set("projectId", r.ProjectId);
        obj.Set("slug", r.Slug);
        obj.Set("title", r.Title);
        obj.Set("versionId", r.VersionId);
        obj.Set("versionNumber", r.VersionNumber);
        obj.Set("modId", r.ModId == null ? JsValue.Null : new JsString(r.ModId));
        return obj;
    }

    private static JsObject ToJsVersionInfo(Engine engine, PluginCatalogVersionInfo v)
    {
        var obj = new JsObject(engine);
        obj.Set("source", v.Source);
        obj.Set("projectId", v.ProjectId);
        obj.Set("projectTitle", v.ProjectTitle);
        obj.Set("versionId", v.VersionId);
        obj.Set("versionNumber", v.VersionNumber);
        obj.Set("fileName", v.FileName);
        obj.Set("downloadUrl", v.DownloadUrl);
        obj.Set("fileSize", v.FileSize);
        obj.Set("sha512", v.Sha512 == null ? JsValue.Null : new JsString(v.Sha512));
        obj.Set("sha1", v.Sha1 == null ? JsValue.Null : new JsString(v.Sha1));
        obj.Set("gameVersions", ToJsStringArray(engine, v.GameVersions));
        obj.Set("loaders", ToJsStringArray(engine, v.Loaders));
        return obj;
    }

    private static JsObject ToJsInstallResult(Engine engine, PluginCatalogInstallResult res)
    {
        var obj = new JsObject(engine);
        obj.Set("success", JsPluginInstance.ToJsBool(res.Success));
        obj.Set("instanceId", res.InstanceId);
        obj.Set("installedFileName", res.InstalledFileName);
        obj.Set("installedPath", res.InstalledPath);
        obj.Set("backupFilePath", res.BackupFilePath == null ? JsValue.Null : new JsString(res.BackupFilePath));
        obj.Set("error", res.Error == null ? JsValue.Null : new JsString(res.Error));
        return obj;
    }

    internal static JsArray ToJsStringArray(Engine engine, IReadOnlyList<string> items)
    {
        var arr = new JsValue[items.Count];
        for (int i = 0; i < items.Count; i++)
            arr[i] = new JsString(items[i]);
        return new JsArray(engine, arr);
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
