using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins.Ui;

namespace ZenithLauncher.Services.Plugins.Js;

internal sealed class JsPluginInstance : IPluginInstance
{
    private readonly object _engineLock = new();
    private readonly Engine _engine;
    private readonly IPluginHost _host;
    private readonly Dictionary<string, JsonElement> _configData;
    private readonly Action<string, Exception> _onRuntimeError;

    internal readonly List<JsValue> BeforeLaunchHandlers = new();
    internal readonly List<JsValue> GameLaunchedHandlers = new();
    internal readonly List<JsValue> GameExitedHandlers = new();
    internal readonly List<JsValue> LogReceivedHandlers = new();
    internal readonly List<JsValue> GameLogHandlers = new();
    internal readonly List<JsValue> InstanceCreatedHandlers = new();
    internal readonly List<JsValue> InstanceDeletedHandlers = new();
    internal readonly List<JsValue> InstanceSelectedHandlers = new();
    internal readonly List<JsValue> ThemeChangedHandlers = new();
    internal readonly List<JsValue> LanguageChangedHandlers = new();
    internal readonly List<JsValue> SettingChangedHandlers = new();
    internal readonly Dictionary<string, JsValue> SettingButtonHandlers = new(StringComparer.Ordinal);
    internal readonly List<PluginProfileActionDefinition> ProfileActionList = new();
    internal readonly JsTimerController Timers;
    private volatile bool _disposed;
    private int _disposing;
    private int _engineReleased;
    private int _activeExecutions;
    private int _activeUnlockedCalls;
    private int _executionDepth;

    public JsPluginInstance(
        Engine engine,
        PluginManifest manifest,
        IReadOnlyList<PluginSettingSchema> settingsSchema,
        Dictionary<string, JsonElement> configData,
        IPluginHost host,
        Action<string, Exception> onRuntimeError)
    {
        _engine = engine;
        Manifest = manifest;
        SettingsSchema = settingsSchema;
        _configData = configData;
        _host = host;
        _onRuntimeError = onRuntimeError;
        Timers = new JsTimerController(this);
        Visuals = new(this);
        UiCallbacks = new(manifest.Id);
    }

    public PluginManifest Manifest { get; }
    public IReadOnlyList<PluginSettingSchema> SettingsSchema { get; }
    public IReadOnlyList<PluginProfileActionDefinition> ProfileActions => ProfileActionList;
    public bool SubscribesToLogReceived => LogReceivedHandlers.Count > 0 || GameLogHandlers.Count > 0;

    internal Engine Engine => _engine;
    internal JsVisualApi Visuals { get; }
    internal PluginUiCallbacks UiCallbacks { get; }
    internal object EngineLock => _engineLock;
    internal IPluginHost Host => _host;
    internal Dictionary<string, JsonElement> ConfigData => _configData;
    internal bool IsDisposed => _disposed;

    internal void ReportRuntimeError(Exception ex) => _onRuntimeError(Manifest.Id, ex);

    /// <summary>
    /// Enters a Jint execution scope while already holding <see cref="EngineLock"/>.
    /// Resets execution constraints only at top-level depth (0) so nested JS -> C# -> JS
    /// callbacks cannot clobber the outer invocation's timeout, statement, or memory tracking.
    /// </summary>
    internal void ExecuteWhileHoldingLock(Action action)
    {
        if (_disposed)
            return;
        if (_executionDepth == 0)
            _engine.Constraints.Reset();
        _executionDepth++;
        Interlocked.Increment(ref _activeExecutions);
        try
        {
            action();
        }
        finally
        {
            _executionDepth--;
            if (Interlocked.Decrement(ref _activeExecutions) == 0 && _disposed)
                TryReleaseEngineLocked();
        }
    }

    internal T ExecuteWhileHoldingLock<T>(Func<T> action)
    {
        if (_disposed)
            throw new OperationCanceledException("Plugin unloaded.");
        if (_executionDepth == 0)
            _engine.Constraints.Reset();
        _executionDepth++;
        Interlocked.Increment(ref _activeExecutions);
        try
        {
            return action();
        }
        finally
        {
            _executionDepth--;
            if (Interlocked.Decrement(ref _activeExecutions) == 0 && _disposed)
                TryReleaseEngineLocked();
        }
    }

    // Called while holding EngineLock right before temporarily releasing it for blocking HTTP I/O.
    internal int BeginUnlockedCall()
    {
        Interlocked.Increment(ref _activeUnlockedCalls);
        int savedDepth = _executionDepth;
        _executionDepth = 0;
        return savedDepth;
    }

    // Called while holding EngineLock immediately after re-acquiring it from blocking HTTP I/O.
    internal void EndUnlockedCall(int savedDepth)
    {
        _executionDepth += savedDepth;
        Interlocked.Decrement(ref _activeUnlockedCalls);
    }

    internal void ExecuteLocked(Action action)
    {
        lock (_engineLock)
        {
            if (_disposed) return;
            ExecuteWhileHoldingLock(action);
        }
    }

    internal static bool IsNullOrUndef(JsValue val) => val.IsNull() || val.IsUndefined();

    internal static JsValue ArgAt(JsValue[] args, int index) =>
        index >= 0 && index < args.Length ? args[index] : JsValue.Undefined;

    internal static JsBoolean ToJsBool(bool value) => value ? JsBoolean.True : JsBoolean.False;

    internal static string? ReadJsString(JsValue v) =>
        v.IsString() ? v.AsString() : null;

    internal static double? ReadJsNumber(JsValue v) =>
        v.IsNumber() ? v.AsNumber() : null;

    internal ClrFunction HostFn(string name, Func<JsValue, JsValue[], JsValue> body) =>
        new(_engine, name, (thisObj, fnArgs) =>
        {
            if (_disposed || _host.LifetimeToken.IsCancellationRequested)
                throw new JavaScriptException(_engine.Intrinsics.Error, "Plugin unloaded.");
            try
            {
                return body(thisObj, fnArgs);
            }
            catch (Exception ex) when (ex is not JavaScriptException and not JintException and not OperationCanceledException)
            {
                throw new JavaScriptException(_engine.Intrinsics.Error, ex.Message);
            }
        });

    internal JsValue RunBoolPromise(Func<Task<bool>> work) =>
        RunJsPromise(work, ToJsBool);

    internal JsValue RunJsPromise<T>(Func<Task<T>> work, Func<T, JsValue> mapResult)
    {
        var promise = _engine.Advanced.RegisterPromise();
        _ = Task.Run(async () =>
        {
            T value;
            try
            {
                value = await work().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lock (_engineLock)
                {
                    if (_disposed) return;
                    try
                    {
                        ExecuteWhileHoldingLock(() =>
                        {
                            promise.Reject(new JsString(ex.Message));
                            _engine.Advanced.ProcessTasks();
                        });
                    }
                    catch (Exception procEx)
                    {
                        _onRuntimeError(Manifest.Id, procEx);
                    }
                }
                return;
            }

            lock (_engineLock)
            {
                if (_disposed) return;
                try
                {
                    ExecuteWhileHoldingLock(() =>
                    {
                        promise.Resolve(mapResult(value));
                        _engine.Advanced.ProcessTasks();
                    });
                }
                catch (Exception procEx)
                {
                    _onRuntimeError(Manifest.Id, procEx);
                }
            }
        });

        return promise.Promise;
    }

    // Subscribe under the engine lock, but never wait there: host timers and I/O need it to settle.
    private Task? ObservePromise(JsValue result)
    {
        Task? awaitedPromise = null;
        if (result is ObjectInstance obj && !IsNullOrUndef(obj.Get("then")))
        {
            var thenVal = obj.Get("then");
            if (thenVal is Jint.Native.Function.Function)
            {
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var onResolve = new ClrFunction(_engine, "onFulfilled", (_, _) =>
                {
                    tcs.TrySetResult();
                    return JsValue.Undefined;
                });
                var onReject = new ClrFunction(_engine, "onRejected", (_, errArgs) =>
                {
                    var msg = errArgs.Length > 0 && !IsNullOrUndef(errArgs[0])
                        ? errArgs[0].ToString()
                        : "JS Promise rejected.";
                    tcs.TrySetException(new InvalidOperationException(msg));
                    return JsValue.Undefined;
                });
                _engine.Invoke(thenVal, obj, new JsValue[] { onResolve, onReject });
                awaitedPromise = tcs.Task;
            }
        }

        _engine.Advanced.ProcessTasks();
        return awaitedPromise;
    }

    public Task<BeforeLaunchContext> InvokeBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default)
    {
        if (BeforeLaunchHandlers.Count == 0) return Task.FromResult(context);
        return Task.Run(async () =>
        {
            JsValue[] handlers;
            lock (_engineLock) handlers = BeforeLaunchHandlers.ToArray();
            var info = context.Instance;
            foreach (var cb in handlers)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    Task? pending;
                    JsObject ctxObj;
                    lock (_engineLock)
                    {
                        if (_disposed) return context;
                        JsObject? createdCtx = null;
                        Task? createdPending = null;
                        ExecuteWhileHoldingLock(() =>
                        {
                            createdCtx = new JsObject(_engine);
                        var jvmArray = new JsArray(_engine, context.ExtraJvmArgs.Select(a => (JsValue)new JsString(a)).ToArray());
                        var envObj = new JsObject(_engine);
                        foreach (var kv in context.EnvVars)
                            envObj.Set(kv.Key, kv.Value);
                        var gameArgsArray = new JsArray(_engine, context.GameArgs.Select(a => (JsValue)new JsString(a)).ToArray());

                            createdCtx.Set("instance", ToJsInstanceObject(info));
                            createdCtx.Set("extraJvmArgs", jvmArray);
                            createdCtx.Set("envVars", envObj);
                            createdCtx.Set("gameArgs", gameArgsArray);
                            createdCtx.Set("cancel", ToJsBool(context.Cancel));
                            createdCtx.Set("cancelReason", new JsString(context.CancelReason ?? string.Empty));
                            createdCtx.Set("addJvmArg", new ClrFunction(_engine, "addJvmArg", (_, fnArgs) =>
                            {
                                var val0 = ArgAt(fnArgs, 0);
                                var val = IsNullOrUndef(val0) ? null : val0.ToString();
                                if (!string.IsNullOrWhiteSpace(val))
                                    jvmArray.Push(new JsString(val));
                                return JsValue.Undefined;
                            }));
                            createdCtx.Set("setEnv", new ClrFunction(_engine, "setEnv", (_, fnArgs) =>
                            {
                                var key0 = ArgAt(fnArgs, 0);
                                var val1 = ArgAt(fnArgs, 1);
                                var keyStr = IsNullOrUndef(key0) ? null : key0.ToString();
                                if (!string.IsNullOrWhiteSpace(keyStr))
                                    envObj.Set(keyStr.Trim(), IsNullOrUndef(val1) ? string.Empty : val1.ToString());
                                return JsValue.Undefined;
                            }));
                            createdCtx.Set("addGameArg", new ClrFunction(_engine, "addGameArg", (_, fnArgs) =>
                            {
                                var val0 = ArgAt(fnArgs, 0);
                                var val = IsNullOrUndef(val0) ? null : val0.ToString();
                                if (!string.IsNullOrWhiteSpace(val))
                                    gameArgsArray.Push(new JsString(val));
                                return JsValue.Undefined;
                            }));

                            createdPending = ObservePromise(_engine.Call(cb, new JsValue[] { createdCtx }));
                        });
                        ctxObj = createdCtx!;
                        pending = createdPending;
                    }
                    if (pending != null)
                        await pending.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    lock (_engineLock)
                    {
                        if (_disposed) return context;
                        ExecuteWhileHoldingLock(() =>
                        {
                            context.Cancel = TypeConverter.ToBoolean(ctxObj.Get("cancel"));
                        var reasonVal = ctxObj.Get("cancelReason");
                        if (!IsNullOrUndef(reasonVal))
                        {
                            var reasonStr = reasonVal.ToString();
                            if (!string.IsNullOrWhiteSpace(reasonStr))
                                context.CancelReason = reasonStr;
                        }

                        var updatedArgs = ctxObj.Get("extraJvmArgs");
                        context.ExtraJvmArgs.Clear();
                        if (!IsNullOrUndef(updatedArgs) && updatedArgs.IsArray())
                        {
                            foreach (var item in updatedArgs.AsArray())
                            {
                                if (!IsNullOrUndef(item))
                                {
                                    var argStr = item.ToString().Trim();
                                    if (!string.IsNullOrEmpty(argStr))
                                        context.ExtraJvmArgs.Add(argStr);
                                }
                            }
                        }

                        var updatedEnv = ctxObj.Get("envVars");
                        context.EnvVars.Clear();
                        if (updatedEnv is ObjectInstance updatedEnvObj && updatedEnv is not JsArray)
                        {
                            foreach (var prop in updatedEnvObj.GetOwnProperties())
                            {
                                var envKey = prop.Key.AsString();
                                if (!string.IsNullOrWhiteSpace(envKey) && !IsNullOrUndef(prop.Value.Value))
                                    context.EnvVars[envKey.Trim()] = prop.Value.Value.ToString();
                            }
                        }

                        var updatedGameArgs = ctxObj.Get("gameArgs");
                        context.GameArgs.Clear();
                        if (!IsNullOrUndef(updatedGameArgs) && updatedGameArgs.IsArray())
                        {
                            foreach (var item in updatedGameArgs.AsArray())
                            {
                                if (!IsNullOrUndef(item))
                                {
                                    var argStr = item.ToString().Trim();
                                    if (!string.IsNullOrEmpty(argStr))
                                        context.GameArgs.Add(argStr);
                                }
                            }
                        }

                        });
                        if (context.Cancel) break;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { _onRuntimeError(Manifest.Id, ex); }
            }
            return context;
        }, ct);
    }

    public Task InvokeGameLaunchedAsync(PluginInstanceInfo instance) =>
        InvokeHandlersAsync(GameLaunchedHandlers, () => new JsValue[] { ToJsInstanceObject(instance) });

    public Task InvokeGameExitedAsync(PluginInstanceInfo instance, int exitCode) =>
        InvokeGameExitedAsync(new PluginGameExitInfo { Instance = instance, ExitCode = exitCode });

    public Task InvokeGameExitedAsync(PluginGameExitInfo exitInfo) =>
        InvokeHandlersAsync(GameExitedHandlers, () =>
        {
            var details = new JsObject(_engine);
            var tailArr = new JsArray(_engine, exitInfo.TailLogs.Select(l => (JsValue)new JsString(l ?? string.Empty)).ToArray());
            details.Set("launchSessionId", exitInfo.Instance.LaunchSessionId);
            details.Set("tailLogs", tailArr);
            details.Set("crashReportPath", string.IsNullOrWhiteSpace(exitInfo.CrashReportPath)
                ? JsValue.Null
                : new JsString(exitInfo.CrashReportPath));
            details.Set("latestLogPath", string.IsNullOrWhiteSpace(exitInfo.LatestLogPath)
                ? JsValue.Null
                : new JsString(exitInfo.LatestLogPath));
            details.Set("jvmErrorLogPath", string.IsNullOrWhiteSpace(exitInfo.JvmErrorLogPath)
                ? JsValue.Null
                : new JsString(exitInfo.JvmErrorLogPath));

            return new JsValue[]
            {
                ToJsInstanceObject(exitInfo.Instance),
                new JsNumber(exitInfo.ExitCode),
                details
            };
        });

    public void InvokeLogReceived(string line) => InvokeGameLog(new("", "", DateTimeOffset.UtcNow, "launcher", line));

    public void InvokeGameLog(PluginLogEntry entry)
    {
        lock (_engineLock)
        {
            if (_disposed) return;
            foreach (var cb in LogReceivedHandlers.ToArray())
            {
                try
                {
                    ExecuteWhileHoldingLock(() => _engine.Call(cb, new JsValue[] { new JsString(entry.Message) }));
                }
                catch (Exception ex) { _onRuntimeError(Manifest.Id, ex); }
            }
            foreach (var cb in GameLogHandlers.ToArray())
            {
                try
                {
                    ExecuteWhileHoldingLock(() =>
                    {
                        var line = new JsObject(_engine);
                        line.Set("launchSessionId", entry.LaunchSessionId);
                        line.Set("instanceId", entry.InstanceId);
                        line.Set("timestamp", entry.Timestamp.ToString("O"));
                        line.Set("stream", entry.Stream);
                        line.Set("message", entry.Message);
                        _engine.Call(cb, new JsValue[] { line });
                    });
                }
                catch (Exception ex) { _onRuntimeError(Manifest.Id, ex); }
            }
        }
    }

    public Task InvokeInstanceCreatedAsync(PluginInstanceInfo instance) =>
        InvokeHandlersAsync(InstanceCreatedHandlers, () => new JsValue[] { ToJsInstanceObject(instance) });

    public Task InvokeInstanceDeletedAsync(string instanceId) =>
        InvokeHandlersAsync(InstanceDeletedHandlers, () => new JsValue[] { new JsString(instanceId) });

    public Task InvokeInstanceSelectedAsync(PluginInstanceInfo? instance) =>
        InvokeHandlersAsync(InstanceSelectedHandlers, () => new JsValue[] { instance == null ? JsValue.Null : ToJsInstanceObject(instance) });

    public Task InvokeThemeChangedAsync(string accentHex) =>
        InvokeHandlersAsync(ThemeChangedHandlers, () => new JsValue[] { new JsString(accentHex ?? string.Empty) });

    public Task InvokeLanguageChangedAsync(string languageCode) =>
        InvokeHandlersAsync(LanguageChangedHandlers, () => new JsValue[] { new JsString(languageCode ?? string.Empty) });

    public void NotifySettingChanged(string key, object? value)
    {
        lock (_engineLock)
        {
            if (_disposed) return;
            _configData[key] = PluginJsonHelper.ToJsonElement(value);
            if (SettingChangedHandlers.Count == 0)
                return;

            foreach (var cb in SettingChangedHandlers)
            {
                try
                {
                    ExecuteWhileHoldingLock(() =>
                    {
                        var jsVal = JsonElementToJsValue(_configData[key]);
                        _engine.Call(cb, new JsValue[] { new JsString(key), jsVal });
                    });
                }
                catch (Exception ex)
                {
                    _onRuntimeError(Manifest.Id, ex);
                }
            }
        }
    }

    public Task InvokeSettingButtonAsync(string key)
    {
        if (!SettingButtonHandlers.TryGetValue(key, out var cb))
            return Task.CompletedTask;

        return Task.Run(() =>
        {
            lock (_engineLock)
            {
                if (_disposed) return;
                try
                {
                    ExecuteWhileHoldingLock(() => _engine.Call(cb, Array.Empty<JsValue>()));
                }
                catch (Exception ex)
                {
                    _onRuntimeError(Manifest.Id, ex);
                }
            }
        });
    }

    internal void DispatchJsCallbackAsync(JsValue fn, params object?[] args) =>
        _ = Task.Run(() => InvokeJsCallbackDirect(fn, args));

    internal Task InvokeJsCallbackMaybePromiseAsync(JsValue fn, params JsValue[] args)
    {
        if (IsNullOrUndef(fn))
            return Task.CompletedTask;

        return Task.Run(async () =>
        {
            Task? awaitedPromise = null;
            lock (_engineLock)
            {
                if (_disposed)
                    return;

                try
                {
                    awaitedPromise = ExecuteWhileHoldingLock(() =>
                    {
                        var result = _engine.Call(fn, args);
                        return ObservePromise(result);
                    });
                }
                catch (Exception ex)
                {
                    _onRuntimeError(Manifest.Id, ex);
                }
            }

            if (awaitedPromise != null)
            {
                try
                {
                    await awaitedPromise.WaitAsync(TimeSpan.FromSeconds(30), _host.LifetimeToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_host.LifetimeToken.IsCancellationRequested || _disposed)
                {
                    // Expected when unloading while a callback promise is pending.
                }
                catch (Exception ex)
                {
                    _onRuntimeError(Manifest.Id, ex);
                }
            }
        });
    }

    internal void InvokeJsCallbackDirect(JsValue fn, params object?[] args)
    {
        lock (_engineLock)
        {
            if (_disposed) return;
            try
            {
                ExecuteWhileHoldingLock(() =>
                {
                    var jsArgs = args.Select(ClrToJsValue).ToArray();
                    _engine.Call(fn, jsArgs);
                    _engine.Advanced.ProcessTasks();
                });
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }
    }

    internal JsObject ToJsInstanceObject(PluginInstanceInfo info)
    {
        var obj = new JsObject(_engine);
        obj.Set("id", info.Id);
        obj.Set("launchSessionId", info.LaunchSessionId);
        obj.Set("name", info.Name);
        obj.Set("version", info.Version);
        obj.Set("loaderType", info.LoaderType);
        obj.Set("loaderVersion", info.LoaderVersion);
        obj.Set("path", info.Path);
        obj.Set("group", info.Group);
        obj.Set("isRunning", ToJsBool(info.IsRunning));
        return obj;
    }

    internal JsObject ToJsAccountListObject(PluginAccountListEntry acc)
    {
        var obj = new JsObject(_engine);
        obj.Set("id", acc.Id);
        obj.Set("username", acc.Username);
        obj.Set("accountType", acc.AccountType);
        obj.Set("isActive", ToJsBool(acc.IsActive));
        return obj;
    }

    internal JsValue JsonElementToJsValue(JsonElement elem)
    {
        return elem.ValueKind switch
        {
            JsonValueKind.True => JsBoolean.True,
            JsonValueKind.False => JsBoolean.False,
            JsonValueKind.Null or JsonValueKind.Undefined => JsValue.Null,
            JsonValueKind.Number => new JsNumber(elem.GetDouble()),
            JsonValueKind.String => new JsString(elem.GetString() ?? string.Empty),
            JsonValueKind.Array or JsonValueKind.Object => new Jint.Native.Json.JsonParser(_engine).Parse(elem.GetRawText()),
            _ => JsValue.Undefined
        };
    }

    internal JsonElement JsValueToJsonElement(JsValue val)
    {
        if (IsNullOrUndef(val))
            return PluginJsonHelper.ToJsonElement(null);
        if (val.IsBoolean())
            return PluginJsonHelper.ToJsonElement(val.AsBoolean());
        if (val.IsNumber())
            return PluginJsonHelper.ToJsonElement(val.AsNumber());
        if (val.IsString())
            return PluginJsonHelper.ToJsonElement(val.AsString());

        var raw = new Jint.Native.Json.JsonSerializer(_engine).Serialize(val).ToString();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "null" : raw);
        return doc.RootElement.Clone();
    }

    internal JsValue ClrToJsValue(object? val) => val switch
    {
        null => JsValue.Null,
        bool b => ToJsBool(b),
        int i => new JsNumber(i),
        long l => new JsNumber(l),
        double d => new JsNumber(d),
        float f => new JsNumber(f),
        string s => new JsString(s),
        _ => new JsString(val.ToString() ?? string.Empty)
    };

    private Task InvokeHandlersAsync(List<JsValue> handlers, Func<JsValue[]> argsFactory)
    {
        if (handlers.Count == 0)
            return Task.CompletedTask;

        return Task.Run(() =>
        {
            lock (_engineLock)
            {
                if (_disposed) return;
                foreach (var cb in handlers)
                {
                    try
                    {
                        ExecuteWhileHoldingLock(() => _engine.Call(cb, argsFactory()));
                    }
                    catch (Exception ex)
                    {
                        _onRuntimeError(Manifest.Id, ex);
                    }
                }
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposing, 1) != 0) return;
        _disposed = true;
        UiCallbacks.Dispose();
        Timers.CancelAll();
        // A callback may be waiting for the manager's state lock during rollback.
        // Never block that lock on the engine while a background invocation finishes;
        // defer Engine.Dispose() until all active Jint frames and unlocked I/O calls exit.
        if (!Monitor.TryEnter(_engineLock))
        {
            _ = Task.Run(() => { lock (_engineLock) TryReleaseEngineLocked(); });
            return;
        }
        try { TryReleaseEngineLocked(); }
        finally { Monitor.Exit(_engineLock); }
    }

    private void TryReleaseEngineLocked()
    {
        if (!_disposed) return;
        if (Volatile.Read(ref _activeExecutions) != 0 || Volatile.Read(ref _activeUnlockedCalls) != 0)
            return;
        if (Interlocked.Exchange(ref _engineReleased, 1) != 0)
            return;
        ReleaseEngine();
    }

    private void ReleaseEngine()
    {
        BeforeLaunchHandlers.Clear();
        GameLaunchedHandlers.Clear();
        GameExitedHandlers.Clear();
        LogReceivedHandlers.Clear();
        GameLogHandlers.Clear();
        InstanceCreatedHandlers.Clear();
        InstanceDeletedHandlers.Clear();
        InstanceSelectedHandlers.Clear();
        ThemeChangedHandlers.Clear();
        LanguageChangedHandlers.Clear();
        SettingChangedHandlers.Clear();
        SettingButtonHandlers.Clear();
        ProfileActionList.Clear();
        _engine.Dispose();
    }
}
