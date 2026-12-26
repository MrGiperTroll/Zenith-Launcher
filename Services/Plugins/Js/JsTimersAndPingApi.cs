using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Js;

internal sealed class JsTimerController
{
    private const int MinTimeoutMs = 50;
    private const int MinIntervalMs = 500;
    internal const int MaxActiveTimers = 64;

    private readonly JsPluginInstance _ctx;
    private readonly Dictionary<int, CancellationTokenSource> _timers = new();
    private readonly object _timersLock = new();
    private int _nextTimerId;

    public JsTimerController(JsPluginInstance ctx)
    {
        _ctx = ctx;
    }

    public JsObject BuildApiObject()
    {
        var timersObj = new JsObject(_ctx.Engine);
        timersObj.Set("setTimeout", _ctx.HostFn("setTimeout", (thisObj, args) =>
        {
            var cb = JsPluginInstance.ArgAt(args, 0);
            if (JsPluginInstance.IsNullOrUndef(cb))
                return new JsNumber(0);

            var msRaw = JsPluginInstance.ArgAt(args, 1).IsNumber() ? (int)JsPluginInstance.ArgAt(args, 1).AsNumber() : MinTimeoutMs;
            int delayMs = Math.Max(MinTimeoutMs, msRaw);
            int id = RegisterTimer(cts =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(delayMs, cts.Token).ConfigureAwait(false);
                        if (!cts.IsCancellationRequested && !_ctx.IsDisposed)
                            _ctx.InvokeJsCallbackDirect(cb);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { _ctx.ReportRuntimeError(ex); }
                    finally { RemoveTimerById(cts); }
                });
            });
            return new JsNumber(id);
        }));

        timersObj.Set("setInterval", _ctx.HostFn("setInterval", (thisObj, args) =>
        {
            var cb = JsPluginInstance.ArgAt(args, 0);
            if (JsPluginInstance.IsNullOrUndef(cb))
                return new JsNumber(0);

            var msRaw = JsPluginInstance.ArgAt(args, 1).IsNumber() ? (int)JsPluginInstance.ArgAt(args, 1).AsNumber() : MinIntervalMs;
            int intervalMs = Math.Max(MinIntervalMs, msRaw);
            int id = RegisterTimer(cts =>
            {
                _ = Task.Run(async () =>
                {
                    using var periodic = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
                    try
                    {
                        while (await periodic.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
                        {
                            if (cts.IsCancellationRequested || _ctx.IsDisposed)
                                break;
                            _ctx.InvokeJsCallbackDirect(cb);
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { _ctx.ReportRuntimeError(ex); }
                    finally { RemoveTimerById(cts); }
                });
            });
            return new JsNumber(id);
        }));

        var clearFn = _ctx.HostFn("clearTimer", (_, args) =>
        {
            if (JsPluginInstance.ArgAt(args, 0).IsNumber())
                CancelTimerById((int)JsPluginInstance.ArgAt(args, 0).AsNumber());
            return JsValue.Undefined;
        });
        timersObj.Set("clearTimeout", clearFn);
        timersObj.Set("clearInterval", clearFn);
        return timersObj;
    }

    public void CancelAll()
    {
        List<CancellationTokenSource> toCancel;
        lock (_timersLock)
        {
            toCancel = _timers.Values.ToList();
            _timers.Clear();
        }

        foreach (var cts in toCancel)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    private int RegisterTimer(Action<CancellationTokenSource> starter)
    {
        if (_ctx.IsDisposed)
            return 0;

        var cts = new CancellationTokenSource();
        int id;
        lock (_timersLock)
        {
            if (_ctx.IsDisposed)
            {
                cts.Dispose();
                return 0;
            }
            if (_timers.Count >= MaxActiveTimers)
            {
                cts.Dispose();
                throw new InvalidOperationException($"Active timer limit ({MaxActiveTimers}) exceeded.");
            }
            id = ++_nextTimerId;
            _timers[id] = cts;
        }

        starter(cts);
        return id;
    }

    private void CancelTimerById(int id)
    {
        CancellationTokenSource? cts = null;
        lock (_timersLock)
        {
            if (_timers.Remove(id, out var found))
                cts = found;
        }

        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    private void RemoveTimerById(CancellationTokenSource cts)
    {
        lock (_timersLock)
        {
            var key = _timers.FirstOrDefault(kv => ReferenceEquals(kv.Value, cts)).Key;
            if (key != 0)
                _timers.Remove(key);
        }
        try { cts.Dispose(); } catch { }
    }
}

internal static class JsTimersAndPingApi
{
    public static JsObject BuildMinecraftApiObject(JsPluginInstance ctx)
    {
        var engine = ctx.Engine;
        var mcObj = new JsObject(engine);
        mcObj.Set("pingServer", ctx.HostFn("pingServer", (thisObj, args) =>
        {
            var hostArg = JsPluginInstance.ArgAt(args, 0);
            var host = JsPluginInstance.IsNullOrUndef(hostArg) ? string.Empty : hostArg.ToString();
            int port = 25565;
            int timeoutMs = 4000;
            JsValue callback = JsValue.Undefined;

            var a1 = JsPluginInstance.ArgAt(args, 1);
            var a2 = JsPluginInstance.ArgAt(args, 2);
            var a3 = JsPluginInstance.ArgAt(args, 3);
            if (a1.IsNumber())
            {
                port = (int)a1.AsNumber();
                if (a2.IsNumber())
                {
                    timeoutMs = (int)a2.AsNumber();
                    if (!JsPluginInstance.IsNullOrUndef(a3))
                        callback = a3;
                }
                else if (!JsPluginInstance.IsNullOrUndef(a2))
                {
                    callback = a2;
                }
                else if (!JsPluginInstance.IsNullOrUndef(a3))
                {
                    callback = a3;
                }
            }
            else if (!JsPluginInstance.IsNullOrUndef(a1))
            {
                callback = a1;
            }

            var promise = engine.Advanced.RegisterPromise();
            _ = Task.Run(async () =>
            {
                PluginServerPingResult result;
                try
                {
                    result = await ctx.Host.PingMinecraftServerAsync(host, port, timeoutMs).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    result = new PluginServerPingResult
                    {
                        Success = false,
                        Error = ex.Message
                    };
                }

                lock (ctx.EngineLock)
                {
                    if (ctx.IsDisposed) return;
                    try
                    {
                        var jsRes = ctx.ExecuteWhileHoldingLock(() =>
                        {
                            var obj = ToJsPingResult(ctx, result);
                            promise.Resolve(obj);
                            return obj;
                        });
                        if (!JsPluginInstance.IsNullOrUndef(callback))
                        {
                            try
                            {
                                ctx.ExecuteWhileHoldingLock(() => engine.Call(callback, new JsValue[] { jsRes }));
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
            });

            return promise.Promise;
        }));
        return mcObj;
    }

    private static JsObject ToJsPingResult(JsPluginInstance ctx, PluginServerPingResult r)
    {
        var obj = new JsObject(ctx.Engine);
        obj.Set("success", JsPluginInstance.ToJsBool(r.Success));
        obj.Set("online", JsPluginInstance.ToJsBool(r.Success));
        obj.Set("motd", r.Motd ?? string.Empty);
        obj.Set("version", r.Version ?? string.Empty);
        obj.Set("onlinePlayers", r.OnlinePlayers);
        obj.Set("maxPlayers", r.MaxPlayers);
        obj.Set("max", r.MaxPlayers);
        obj.Set("latencyMs", r.LatencyMs);
        obj.Set("error", r.Success ? (r.Error ?? string.Empty) : (string.IsNullOrWhiteSpace(r.Error) ? "Server unreachable or timed out." : r.Error));
        return obj;
    }
}
