using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Js;

internal static class JsFsAndHttpApi
{
    public static void Attach(JsPluginInstance ctx, JsObject api)
    {
        api.Set("http", BuildHttpObject(ctx));
        api.Set("fs", BuildFsObject(ctx));
    }

    private static JsObject BuildHttpObject(JsPluginInstance ctx)
    {
        var engine = ctx.Engine;
        var httpObj = new JsObject(engine);

        httpObj.Set("get", ctx.HostFn("get", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var url = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var text = RunWithoutEngineLock(ctx, () =>
                ctx.Host is PluginScopedHost scoped
                    ? scoped.HttpGetText(url, ctx.Host.LifetimeToken)
                    : ctx.Host.HttpGetText(url));
            if (ctx.IsDisposed || ctx.Host.LifetimeToken.IsCancellationRequested)
                throw new OperationCanceledException("Plugin was unloaded.");
            return new JsString(text);
        }));

        httpObj.Set("postJson", ctx.HostFn("postJson", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var url = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var bodyArg = JsPluginInstance.ArgAt(args, 1);
            var bodyJson = bodyArg.IsString()
                ? bodyArg.AsString()
                : new Jint.Native.Json.JsonSerializer(engine).Serialize(bodyArg).ToString();
            var text = RunWithoutEngineLock(ctx, () =>
                ctx.Host is PluginScopedHost scoped
                    ? scoped.HttpPostJson(url, bodyJson, ctx.Host.LifetimeToken)
                    : ctx.Host.HttpPostJson(url, bodyJson));
            if (ctx.IsDisposed || ctx.Host.LifetimeToken.IsCancellationRequested)
                throw new OperationCanceledException("Plugin was unloaded.");
            return new JsString(text);
        }));

        httpObj.Set("request", ctx.HostFn("request", (thisObj, args) =>
        {
            var optArg = JsPluginInstance.ArgAt(args, 0);
            var cb = JsPluginInstance.ArgAt(args, 1);
            string url = string.Empty;
            string method = "GET";
            Dictionary<string, string>? headers = null;
            string? body = null;
            int timeoutMs = 15000;

            if (optArg is ObjectInstance opts)
            {
                url = JsPluginInstance.ReadJsString(opts.Get("url")) ?? string.Empty;
                method = JsPluginInstance.ReadJsString(opts.Get("method")) ?? "GET";
                if (opts.Get("timeoutMs").IsNumber())
                    timeoutMs = (int)opts.Get("timeoutMs").AsNumber();

                var rawHeaders = opts.Get("headers");
                if (rawHeaders is ObjectInstance headersObj && rawHeaders is not JsArray)
                {
                    headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var prop in headersObj.GetOwnProperties())
                    {
                        var k = prop.Key.AsString();
                        var v = prop.Value.Value;
                        if (!string.IsNullOrWhiteSpace(k) && !JsPluginInstance.IsNullOrUndef(v))
                            headers[k] = v.ToString();
                    }
                }

                var rawBody = opts.Get("body");
                if (!JsPluginInstance.IsNullOrUndef(rawBody))
                {
                    body = rawBody.IsString()
                        ? rawBody.AsString()
                        : new Jint.Native.Json.JsonSerializer(engine).Serialize(rawBody).ToString();
                }
            }
            else if (!JsPluginInstance.IsNullOrUndef(optArg))
            {
                url = optArg.ToString();
            }

            var reqOptions = new PluginHttpRequestOptions
            {
                Url = url,
                Method = method,
                Headers = headers,
                Body = body,
                TimeoutMs = timeoutMs
            };

            var promise = engine.Advanced.RegisterPromise();
            _ = Task.Run(async () =>
            {
                try
                {
                    var res = await ctx.Host.SendHttpAsync(reqOptions, ctx.Host.LifetimeToken).ConfigureAwait(false);
                    lock (ctx.EngineLock)
                    {
                        if (ctx.IsDisposed) return;
                        try
                        {
                            var jsRes = ctx.ExecuteWhileHoldingLock(() =>
                            {
                                var obj = new JsObject(engine);
                                obj.Set("ok", JsPluginInstance.ToJsBool(res.Ok));
                                obj.Set("status", res.Status);
                                obj.Set("body", res.Body ?? string.Empty);
                                promise.Resolve(obj);
                                return obj;
                            });
                            if (!JsPluginInstance.IsNullOrUndef(cb))
                            {
                                try
                                {
                                    ctx.ExecuteWhileHoldingLock(() => engine.Call(cb, new JsValue[] { jsRes }));
                                }
                                catch (Exception cbEx)
                                {
                                    ctx.ReportRuntimeError(cbEx);
                                }
                            }
                            ctx.ExecuteWhileHoldingLock(() => engine.Advanced.ProcessTasks());
                        }
                        catch (Exception procEx)
                        {
                            ctx.ReportRuntimeError(procEx);
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (ctx.EngineLock)
                    {
                        if (ctx.IsDisposed) return;
                        try
                        {
                            if (!JsPluginInstance.IsNullOrUndef(cb))
                            {
                                try
                                {
                                    ctx.ExecuteWhileHoldingLock(() =>
                                    {
                                        var errObj = new JsObject(engine);
                                        errObj.Set("ok", JsBoolean.False);
                                        errObj.Set("status", 0);
                                        errObj.Set("body", string.Empty);
                                        errObj.Set("error", ex.Message);
                                        engine.Call(cb, new JsValue[] { errObj });
                                    });
                                }
                                catch (Exception cbEx)
                                {
                                    ctx.ReportRuntimeError(cbEx);
                                }
                            }
                            ctx.ExecuteWhileHoldingLock(() =>
                            {
                                promise.Reject(new JsString(ex.Message));
                                engine.Advanced.ProcessTasks();
                            });
                        }
                        catch (Exception procEx)
                        {
                            ctx.ReportRuntimeError(procEx);
                        }
                    }
                }
            });

            return promise.Promise;
        }));

        httpObj.Set("download", ctx.HostFn("download", (thisObj, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var arg1 = JsPluginInstance.ArgAt(args, 1);
            var cb = JsPluginInstance.ArgAt(args, 2);
            var url = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var destPath = JsPluginInstance.IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();

            var promise = engine.Advanced.RegisterPromise();
            _ = Task.Run(async () =>
            {
                try
                {
                    await ctx.Host.DownloadFileAsync(url, destPath, ctx.Host.LifetimeToken).ConfigureAwait(false);
                    var fullDest = Path.GetFullPath(destPath.Trim());
                    lock (ctx.EngineLock)
                    {
                        if (ctx.IsDisposed) return;
                        try
                        {
                            var jsDest = ctx.ExecuteWhileHoldingLock(() =>
                            {
                                var s = new JsString(fullDest);
                                promise.Resolve(s);
                                return s;
                            });
                            if (!JsPluginInstance.IsNullOrUndef(cb))
                            {
                                try
                                {
                                    ctx.ExecuteWhileHoldingLock(() => engine.Call(cb, new JsValue[] { jsDest }));
                                }
                                catch (Exception cbEx)
                                {
                                    ctx.ReportRuntimeError(cbEx);
                                }
                            }
                            ctx.ExecuteWhileHoldingLock(() => engine.Advanced.ProcessTasks());
                        }
                        catch (Exception procEx)
                        {
                            ctx.ReportRuntimeError(procEx);
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (ctx.EngineLock)
                    {
                        if (ctx.IsDisposed) return;
                        try
                        {
                            if (!JsPluginInstance.IsNullOrUndef(cb))
                            {
                                try
                                {
                                    ctx.ExecuteWhileHoldingLock(() => engine.Call(cb, new JsValue[] { JsValue.Null, new JsString(ex.Message) }));
                                }
                                catch (Exception cbEx)
                                {
                                    ctx.ReportRuntimeError(cbEx);
                                }
                            }
                            ctx.ExecuteWhileHoldingLock(() =>
                            {
                                promise.Reject(new JsString(ex.Message));
                                engine.Advanced.ProcessTasks();
                            });
                        }
                        catch (Exception procEx)
                        {
                            ctx.ReportRuntimeError(procEx);
                        }
                    }
                }
            });

            return promise.Promise;
        }));

        return httpObj;
    }

    private static JsObject BuildFsObject(JsPluginInstance ctx)
    {
        var engine = ctx.Engine;
        var fsObj = new JsObject(engine);
        fsObj.Set("dataDir", ctx.HostFn("dataDir", (_, _) =>
            new JsString(ctx.Host.GetPluginDataDir(ctx.Manifest.Id))));
        fsObj.Set("exists", ctx.HostFn("exists", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            return JsPluginInstance.ToJsBool(ctx.Host.FileExists(JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString()));
        }));
        fsObj.Set("dirExists", ctx.HostFn("dirExists", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            return JsPluginInstance.ToJsBool(ctx.Host.DirectoryExists(JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString()));
        }));
        fsObj.Set("readText", ctx.HostFn("readText", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var path = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var arg1 = JsPluginInstance.ArgAt(args, 1);
            if (!JsPluginInstance.IsNullOrUndef(arg1) && arg1.IsNumber() && ctx.Host is PluginScopedHost scopedHost)
            {
                var maxChars = Math.Clamp((int)arg1.AsNumber(), 1, 2_000_000);
                return new JsString(scopedHost.ReadFileTextBounded(path, maxChars));
            }
            if (ctx.Host is PluginScopedHost scopedCapped)
                return new JsString(scopedCapped.ReadFileTextCapped(path, PluginHostFsOperations.MaxJsReadTextChars));
            return new JsString(ctx.Host.ReadFileText(path));
        }));
        fsObj.Set("writeText", ctx.HostFn("writeText", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var arg1 = JsPluginInstance.ArgAt(args, 1);
            var path = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var content = JsPluginInstance.IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
            ctx.Host.WriteFileText(path, content);
            return JsValue.Undefined;
        }));
        fsObj.Set("createDir", ctx.HostFn("createDir", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            ctx.Host.CreateDirectory(JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString());
            return JsValue.Undefined;
        }));
        fsObj.Set("copyDir", ctx.HostFn("copyDir", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var arg1 = JsPluginInstance.ArgAt(args, 1);
            var src = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var dst = JsPluginInstance.IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
            var overwrite = args.Length < 3 || TypeConverter.ToBoolean(JsPluginInstance.ArgAt(args, 2));
            ctx.Host.CopyDirectory(src, dst, overwrite);
            return JsValue.Undefined;
        }));
        fsObj.Set("zipDir", ctx.HostFn("zipDir", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var arg1 = JsPluginInstance.ArgAt(args, 1);
            var src = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var zipPath = JsPluginInstance.IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
            ctx.Host.ZipDirectory(src, zipPath);
            return JsValue.Undefined;
        }));
        fsObj.Set("deleteFile", ctx.HostFn("deleteFile", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            ctx.Host.DeleteFile(JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString());
            return JsValue.Undefined;
        }));
        fsObj.Set("deleteDir", ctx.HostFn("deleteDir", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var path = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var recursive = args.Length < 2 || TypeConverter.ToBoolean(JsPluginInstance.ArgAt(args, 1));
            ctx.Host.DeleteDirectory(path, recursive);
            return JsValue.Undefined;
        }));
        fsObj.Set("move", ctx.HostFn("move", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var arg1 = JsPluginInstance.ArgAt(args, 1);
            var src = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var dst = JsPluginInstance.IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
            var overwrite = args.Length < 3 || TypeConverter.ToBoolean(JsPluginInstance.ArgAt(args, 2));
            ctx.Host.MovePath(src, dst, overwrite);
            return JsValue.Undefined;
        }));
        fsObj.Set("unzip", ctx.HostFn("unzip", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var arg1 = JsPluginInstance.ArgAt(args, 1);
            var zipPath = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var destDir = JsPluginInstance.IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
            var overwrite = args.Length < 3 || TypeConverter.ToBoolean(JsPluginInstance.ArgAt(args, 2));
            ctx.Host.UnzipArchive(zipPath, destDir, overwrite);
            return JsValue.Undefined;
        }));
        fsObj.Set("listDir", ctx.HostFn("listDir", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var path = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            var entries = ctx.Host.ListDirectory(path).Select(e => (JsValue)new JsString(e)).ToArray();
            return new JsArray(engine, entries);
        }));
        fsObj.Set("join", ctx.HostFn("join", (_, args) =>
        {
            var parts = args.Where(a => !JsPluginInstance.IsNullOrUndef(a)).Select(a => a.ToString()).ToArray();
            return parts.Length == 0 ? new JsString(string.Empty) : new JsString(Path.Combine(parts));
        }));
        return fsObj;
    }

    private static T RunWithoutEngineLock<T>(JsPluginInstance ctx, Func<T> work)
    {
        bool heldLock = Monitor.IsEntered(ctx.EngineLock);
        int savedDepth = heldLock ? ctx.BeginUnlockedCall() : 0;
        int exitCount = 0;
        while (Monitor.IsEntered(ctx.EngineLock))
        {
            Monitor.Exit(ctx.EngineLock);
            exitCount++;
        }

        try
        {
            return work();
        }
        finally
        {
            for (int i = 0; i < exitCount; i++)
                Monitor.Enter(ctx.EngineLock);
            if (heldLock)
                ctx.EndUnlockedCall(savedDepth);
        }
    }
}
