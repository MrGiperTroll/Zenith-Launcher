using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Input;
using Jint;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using ZenithLauncher.PluginApi;
using static ZenithLauncher.Services.Plugins.Js.JsPluginInstance;

namespace ZenithLauncher.Services.Plugins.Js;

internal static class JsExchangeApi
{
    internal static void Attach(JsPluginInstance ctx, JsObject api)
    {
        if (ctx.Host is not PluginScopedHost host || host.LifecycleScope == null) return;
        var bus = host.GetRequiredService<IPluginEventBus>();
        var commands = host.GetRequiredService<IPluginCommandRegistry>();
        var hooks = host.GetRequiredService<IPluginOperationHooks>();
        var engine = ctx.Engine;
        var events = new JsObject(engine);
        var registry = new JsObject(engine);
        static string Id(JsValue[] args) => ReadJsString(ArgAt(args, 0)) ?? throw new ArgumentException("id");
        static Function Callback(JsValue[] args) => ArgAt(args, 1) as Function ?? throw new ArgumentException("callback");
        JsObject Handle(IDisposable handle)
        {
            var obj = new JsObject(engine);
            obj.Set("remove", ctx.HostFn("remove", (_, _) => { handle.Dispose(); return JsValue.Undefined; }));
            return obj;
        }

        PluginRequestHandler Handler(JsValue[] args)
        {
            var fn = Callback(args);
            return (message, ct) => InvokeAsync(ctx, fn, message, ct);
        }

        events.Set("subscribe", ctx.HostFn("subscribe", (_, args) =>
        {
            var handler = Handler(args);
            return Handle(bus.Subscribe(Id(args), (message, ct) => handler(message, ct)));
        }));
        events.Set("export", ctx.HostFn("export", (_, args) => Handle(bus.Export(Id(args), Handler(args)))));
        registry.Set("register", ctx.HostFn("register", (_, args) =>
        {
            var hotkey = ReadJsString(ArgAt(args, 2));
            if (hotkey != null && !host.IsFullTrust)
            {
                var gesture = KeyGesture.Parse(hotkey);
                if (PluginExchange.IsReservedNonFullTrustShortcut(gesture))
                    throw new ArgumentException("Expected a non-reserved Ctrl, Alt or Meta shortcut.");
            }
            return Handle(commands.Register(Id(args), Handler(args), hotkey));
        }));
        registry.Set("list", ctx.HostFn("list", (_, _) => ctx.JsonElementToJsValue(JsonSerializer.SerializeToElement(
            commands.List().Select(c => new { id = c.Id, owner = c.Owner, hotkey = c.Hotkey })))));
        foreach (var method in new[] { "publish", "request", "execute" })
        {
            (method == "execute" ? registry : events).Set(method, ctx.HostFn(method, (_, args) =>
            {
                var id = Id(args);
                var data = ctx.JsValueToJsonElement(ArgAt(args, 1));
                return ctx.RunJsPromise(async () =>
                {
                    if (method == "execute") return await commands.ExecuteAsync(id, data);
                    if (method == "request") return await bus.RequestAsync(id, data);
                    await bus.PublishAsync(id, data);
                    return default;
                }, ctx.JsonElementToJsValue);
            }));
        }
        api.Set("bus", events);
        api.Set("commands", registry);

        foreach (var method in new[] { "before", "after" })
        {
            api.Get("hooks").AsObject().Set(method, ctx.HostFn(method, (_, args) =>
            {
                if (!Enum.TryParse<PluginOperationKind>(Id(args), true, out var kind) || !Enum.IsDefined(kind))
                    throw new ArgumentException("operation");
                var callback = Callback(args);
                var order = (int)(ReadJsNumber(ArgAt(args, 2)) ?? 100);
                void Invoke(PluginOperation operation, BeforeOperationContext? edit)
                {
                    if (kind == PluginOperationKind.AccountSwitch && !host.HasPermission(PluginPermissions.AccountsManage)) return;
                    lock (ctx.EngineLock)
                    {
                        if (ctx.IsDisposed || host.LifetimeToken.IsCancellationRequested) return;
                        ctx.ExecuteWhileHoldingLock(() =>
                        {
                            var arg = new JsObject(engine);
                            arg.Set("kind", kind.ToString());
                            arg.Set("instanceId", operation.InstanceId);
                            arg.Set("subject", operation.Subject);
                            arg.Set("value", operation.Value);
                            arg.Set("cancel", JsBoolean.False);
                            var result = engine.Call(callback, arg);
                            if (result is ObjectInstance obj && obj.Get("then") is Function)
                                throw new InvalidOperationException("Operation hooks must be synchronous.");
                            if (edit == null) return;
                            var canMutate = kind switch
                            {
                                PluginOperationKind.JavaSelect => host.HasPermission(PluginPermissions.JvmAdvanced),
                                PluginOperationKind.AccountSwitch => host.HasPermission(PluginPermissions.AccountsManage),
                                PluginOperationKind.ConfigSave => host.IsFullTrust,
                                _ => host.HasPermission(PluginPermissions.FsInstances)
                            };
                            if (canMutate)
                            {
                                edit.Cancel = arg.Get("cancel") is JsBoolean b && b.AsBoolean();
                                edit.CancelReason = ReadJsString(arg.Get("cancelReason"));
                                edit.Value = ReadJsString(arg.Get("value")) ?? operation.Value;
                            }
                        });
                    }
                }
                return Handle(method == "before" ? hooks.Before(kind, edit => Invoke(edit.Operation, edit), order)
                    : hooks.After(kind, op => Invoke(op, null), order));
            }));
        }
    }

    // Only JSON crosses engine boundaries. Promise continuations hold the lock just for conversion.
    private static Task<JsonElement> InvokeAsync(JsPluginInstance ctx, Function fn, PluginMessage message, CancellationToken token)
    {
        lock (ctx.EngineLock)
        {
            token.ThrowIfCancellationRequested();
            if (ctx.IsDisposed) throw new ObjectDisposedException(ctx.Manifest.Id);
            return ctx.ExecuteWhileHoldingLock(() =>
            {
                var engine = ctx.Engine;
                var result = engine.Call(fn, ctx.JsonElementToJsValue(message.Data), new JsString(message.Sender), new JsString(message.Topic));
                if (result is not ObjectInstance promise || promise.Get("then") is not Function then)
                    return Task.FromResult(ctx.JsValueToJsonElement(result));
                var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
                var resolve = ctx.HostFn("resolve", (_, args) =>
                {
                    try { completion.TrySetResult(ctx.JsValueToJsonElement(ArgAt(args, 0))); }
                    catch (Exception ex) { completion.TrySetException(ex); }
                    return JsValue.Undefined;
                });
                var reject = ctx.HostFn("reject", (_, args) =>
                {
                    completion.TrySetException(new InvalidOperationException(ArgAt(args, 0).ToString()));
                    return JsValue.Undefined;
                });
                engine.Invoke(then, promise, new JsValue[] { resolve, reject });
                engine.Advanced.ProcessTasks();
                return completion.Task.WaitAsync(token);
            });
        }
    }
}
