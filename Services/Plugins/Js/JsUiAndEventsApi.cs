using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins.Ui;

namespace ZenithLauncher.Services.Plugins.Js;

internal static class JsUiAndEventsApi
{
    public static void Attach(JsPluginInstance ctx, JsObject api)
    {
        var engine = ctx.Engine;

        static void Subscribe(List<JsValue> list, JsValue fn)
        {
            if (!JsPluginInstance.IsNullOrUndef(fn))
                list.Add(fn);
        }

        var onBeforeLaunchFn = new ClrFunction(engine, "onBeforeGameLaunch", (_, args) =>
        {
            Subscribe(ctx.BeforeLaunchHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onGameLaunchedFn = new ClrFunction(engine, "onGameLaunched", (_, args) =>
        {
            Subscribe(ctx.GameLaunchedHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onGameExitedFn = new ClrFunction(engine, "onGameExited", (_, args) =>
        {
            Subscribe(ctx.GameExitedHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onGameLogFn = new ClrFunction(engine, "onGameLog", (_, args) =>
        {
            Subscribe(ctx.GameLogHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onLogReceivedFn = new ClrFunction(engine, "onLogReceived", (_, args) =>
        {
            Subscribe(ctx.LogReceivedHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onInstanceCreatedFn = new ClrFunction(engine, "onInstanceCreated", (_, args) =>
        {
            Subscribe(ctx.InstanceCreatedHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onInstanceDeletedFn = new ClrFunction(engine, "onInstanceDeleted", (_, args) =>
        {
            Subscribe(ctx.InstanceDeletedHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onInstanceSelectedFn = new ClrFunction(engine, "onInstanceSelected", (_, args) =>
        {
            Subscribe(ctx.InstanceSelectedHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onThemeChangedFn = new ClrFunction(engine, "onThemeChanged", (_, args) =>
        {
            Subscribe(ctx.ThemeChangedHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onLanguageChangedFn = new ClrFunction(engine, "onLanguageChanged", (_, args) =>
        {
            Subscribe(ctx.LanguageChangedHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onSettingChangedFn = new ClrFunction(engine, "onSettingChanged", (_, args) =>
        {
            Subscribe(ctx.SettingChangedHandlers, JsPluginInstance.ArgAt(args, 0));
            return JsValue.Undefined;
        });
        var onSettingButtonFn = new ClrFunction(engine, "onSettingButton", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var key = arg0.IsString() ? arg0.AsString() : string.Empty;
            var cb = JsPluginInstance.ArgAt(args, 1);
            if (!string.IsNullOrWhiteSpace(key) && !JsPluginInstance.IsNullOrUndef(cb))
                ctx.SettingButtonHandlers[key] = cb;
            return JsValue.Undefined;
        });

        api.Set("onBeforeGameLaunch", onBeforeLaunchFn);
        api.Set("onGameLaunched", onGameLaunchedFn);
        api.Set("onGameExited", onGameExitedFn);
        api.Set("onGameLog", onGameLogFn);
        api.Set("onLogReceived", onLogReceivedFn);
        api.Set("onInstanceCreated", onInstanceCreatedFn);
        api.Set("onInstanceDeleted", onInstanceDeletedFn);
        api.Set("onInstanceSelected", onInstanceSelectedFn);
        api.Set("onThemeChanged", onThemeChangedFn);
        api.Set("onLanguageChanged", onLanguageChangedFn);
        api.Set("onSettingChanged", onSettingChangedFn);
        api.Set("onSettingButton", onSettingButtonFn);

        var eventsObj = new JsObject(engine);
        eventsObj.Set("onBeforeGameLaunch", onBeforeLaunchFn);
        eventsObj.Set("onGameLaunched", onGameLaunchedFn);
        eventsObj.Set("onGameExited", onGameExitedFn);
        eventsObj.Set("onGameLog", onGameLogFn);
        eventsObj.Set("onLogReceived", onLogReceivedFn);
        eventsObj.Set("onInstanceCreated", onInstanceCreatedFn);
        eventsObj.Set("onInstanceDeleted", onInstanceDeletedFn);
        eventsObj.Set("onInstanceSelected", onInstanceSelectedFn);
        eventsObj.Set("onThemeChanged", onThemeChangedFn);
        eventsObj.Set("onLanguageChanged", onLanguageChangedFn);
        eventsObj.Set("onSettingChanged", onSettingChangedFn);
        eventsObj.Set("onSettingButton", onSettingButtonFn);
        api.Set("events", eventsObj);
        api.Set("hooks", eventsObj);

        var registerActionFn = new ClrFunction(engine, "registerProfileAction", (_, args) =>
        {
            RegisterProfileActionFromJs(ctx, args);
            return JsValue.Undefined;
        });
        api.Set("registerProfileAction", registerActionFn);

        var uiObj = new JsObject(engine);
        uiObj.Set("patch", ctx.HostFn("patch", (_, args) => ctx.Visuals.Register(JsPluginInstance.ArgAt(args, 0), false)));
        var copyTextFn = new ClrFunction(engine, "copyText", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var text = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            ctx.Host.CopyTextToClipboard(text);
            return JsValue.Undefined;
        });
        uiObj.Set("showToast", new ClrFunction(engine, "showToast", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var arg1 = JsPluginInstance.ArgAt(args, 1);
            if (arg0 is ObjectInstance obj)
            {
                var msg = JsPluginInstance.ReadJsString(obj.Get("message"))
                    ?? JsPluginInstance.ReadJsString(obj.Get("text"))
                    ?? string.Empty;
                var tone = JsPluginInstance.ReadJsString(obj.Get("tone"))
                    ?? JsPluginInstance.ReadJsString(obj.Get("kind"))
                    ?? JsPluginInstance.ReadJsString(obj.Get("type"));
                if (string.IsNullOrWhiteSpace(tone) && obj.Get("isError").IsBoolean() && obj.Get("isError").AsBoolean())
                    tone = "error";
                ctx.Host.ShowToast(msg, tone);
            }
            else
            {
                var msg = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                var tone = JsPluginInstance.ReadJsString(arg1);
                ctx.Host.ShowToast(msg, tone);
            }
            return JsValue.Undefined;
        }));
        uiObj.Set("showDialog", new ClrFunction(engine, "showDialog", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var arg1 = JsPluginInstance.ArgAt(args, 1);
            var title = JsPluginInstance.IsNullOrUndef(arg0) ? ctx.Manifest.Name : arg0.ToString();
            var msg = JsPluginInstance.IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
            ctx.Host.ShowDialog(title, msg);
            return JsValue.Undefined;
        }));
        uiObj.Set("copyText", copyTextFn);
        uiObj.Set("copyToClipboard", copyTextFn);
        uiObj.Set("addProfileMenuItem", registerActionFn);
        AttachUiSlotsToJs(ctx, uiObj);
        JsModalApi.Attach(ctx, uiObj);
        api.Set("ui", uiObj);
    }

    private static void RegisterProfileActionFromJs(JsPluginInstance ctx, JsValue[] args)
    {
        string? actionId = null;
        string? title = null;
        JsValue callback = JsValue.Undefined;

        if (args.Length >= 1 && args[0] is ObjectInstance defObj)
        {
            actionId = JsPluginInstance.ReadJsString(defObj.Get("id"));
            title = JsPluginInstance.ReadJsString(defObj.Get("title"));
            callback = defObj.Get("run");
            if (callback.IsUndefined()) callback = defObj.Get("handler");
            if (callback.IsUndefined()) callback = defObj.Get("onClick");
        }
        else if (args.Length >= 2)
        {
            title = JsPluginInstance.ReadJsString(args[0]);
            actionId = JsPluginRuntime.SanitizeFallbackId(title ?? "action");
            callback = args[1];
        }

        if (string.IsNullOrWhiteSpace(title) || JsPluginInstance.IsNullOrUndef(callback))
            return;

        var safeTitle = title!;
        var finalId = string.IsNullOrWhiteSpace(actionId) ? JsPluginRuntime.SanitizeFallbackId(safeTitle) : actionId;
        var capturedCallback = callback;

        ctx.ProfileActionList.Add(new PluginProfileActionDefinition
        {
            PluginId = ctx.Manifest.Id,
            ActionId = finalId,
            Title = safeTitle,
            ExecuteAsync = instance => Task.Run(() =>
            {
                lock (ctx.EngineLock)
                {
                    if (ctx.IsDisposed) return;
                    try
                    {
                        ctx.ExecuteWhileHoldingLock(() =>
                        {
                            var instObj = ctx.ToJsInstanceObject(PluginInstanceMapper.FromModel(instance));
                            ctx.Engine.Call(capturedCallback, new JsValue[] { instObj });
                        });
                    }
                    catch (Exception ex)
                    {
                        ctx.ReportRuntimeError(ex);
                    }
                }
            })
        });
    }

    private static void AttachUiSlotsToJs(JsPluginInstance ctx, JsObject uiObj)
    {
        uiObj.Set("addSidebarPage", ctx.HostFn("addSidebarPage", (_, args) =>
        {
            if (JsPluginInstance.ArgAt(args, 0) is not ObjectInstance opts)
                return JsValue.Undefined;

            var id = JsPluginInstance.ReadJsString(opts.Get("id")) ?? string.Empty;
            var title = JsPluginInstance.ReadJsString(opts.Get("title")) ?? id;
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(title))
                return JsValue.Undefined;
            var finalId = string.IsNullOrWhiteSpace(id) ? JsPluginRuntime.SanitizeFallbackId(title) : id;
            var iconSvg = JsPluginInstance.ReadJsString(opts.Get("icon")) ?? JsPluginInstance.ReadJsString(opts.Get("iconSvg"));
            var order = opts.Get("order").IsNumber() ? (int)opts.Get("order").AsNumber() : 100;
            var renderFn = opts.Get("render");
            var staticBlocks = ParseUiBlocksSafe(ctx, opts.Get("blocks"));

            var surface = new PluginDeclarativeSurface(staticBlocks);
            var handle = BuildSurfaceHandleObject(ctx, finalId, surface);

            ctx.Host.RegisterSidebarPage(new PluginSidebarPageDescriptor
            {
                Id = finalId,
                Title = string.IsNullOrWhiteSpace(title) ? finalId : title,
                IconSvgData = iconSvg,
                Order = order,
                Factory = () =>
                {
                    if (!JsPluginInstance.IsNullOrUndef(renderFn))
                    {
                        var initial = EvaluateRenderBlocks(ctx, renderFn, new JsValue[] { handle });
                        if (initial.Count > 0)
                            surface.Update(initial);
                    }
                    return surface.HostControl;
                }
            });

            return handle;
        }));

        uiObj.Set("addHomeWidget", ctx.HostFn("addHomeWidget", (_, args) =>
        {
            if (JsPluginInstance.ArgAt(args, 0) is not ObjectInstance opts)
                return JsValue.Undefined;

            var id = JsPluginInstance.ReadJsString(opts.Get("id")) ?? string.Empty;
            var title = JsPluginInstance.ReadJsString(opts.Get("title")) ?? id;
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(title))
                return JsValue.Undefined;
            var finalId = string.IsNullOrWhiteSpace(id) ? JsPluginRuntime.SanitizeFallbackId(title) : id;
            var placementStr = (JsPluginInstance.ReadJsString(opts.Get("placement")) ?? "top").Trim().ToLowerInvariant();
            var placement = placementStr == "bottom" ? HomeWidgetPlacement.Bottom : HomeWidgetPlacement.Top;
            var order = opts.Get("order").IsNumber() ? (int)opts.Get("order").AsNumber() : 100;
            var renderFn = opts.Get("render");
            var staticBlocks = ParseUiBlocksSafe(ctx, opts.Get("blocks"));

            var surface = new PluginDeclarativeSurface(staticBlocks);
            var handle = BuildSurfaceHandleObject(ctx, finalId, surface);

            if (!JsPluginInstance.IsNullOrUndef(renderFn))
            {
                var initial = EvaluateRenderBlocks(ctx, renderFn, new JsValue[] { handle });
                if (initial.Count > 0)
                    surface.Update(initial);
            }

            ctx.Host.RegisterHomeWidget(new PluginHomeWidgetDescriptor
            {
                Id = finalId,
                Title = string.IsNullOrWhiteSpace(title) ? finalId : title,
                Placement = placement,
                Order = order,
                Factory = () => surface.HostControl
            });

            return handle;
        }));

        uiObj.Set("addInstanceTab", ctx.HostFn("addInstanceTab", (_, args) =>
        {
            if (JsPluginInstance.ArgAt(args, 0) is not ObjectInstance opts)
                return JsValue.Undefined;

            var id = JsPluginInstance.ReadJsString(opts.Get("id")) ?? string.Empty;
            var title = JsPluginInstance.ReadJsString(opts.Get("title")) ?? id;
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(title))
                return JsValue.Undefined;
            var finalId = string.IsNullOrWhiteSpace(id) ? JsPluginRuntime.SanitizeFallbackId(title) : id;
            var iconSvg = JsPluginInstance.ReadJsString(opts.Get("icon")) ?? JsPluginInstance.ReadJsString(opts.Get("iconSvg"));
            var order = opts.Get("order").IsNumber() ? (int)opts.Get("order").AsNumber() : 100;
            var renderFn = opts.Get("render");
            var staticBlocks = ParseUiBlocksSafe(ctx, opts.Get("blocks"));

            ctx.Host.RegisterInstanceTab(new PluginInstanceTabDescriptor
            {
                Id = finalId,
                Title = string.IsNullOrWhiteSpace(title) ? finalId : title,
                IconSvgData = iconSvg,
                Order = order,
                Factory = inst =>
                {
                    var surface = new PluginDeclarativeSurface(staticBlocks);
                    if (!JsPluginInstance.IsNullOrUndef(renderFn))
                    {
                        IReadOnlyList<PluginUiBlock> initial = Array.Empty<PluginUiBlock>();
                        lock (ctx.EngineLock)
                        {
                            if (!ctx.IsDisposed)
                            {
                                var h = BuildSurfaceHandleObject(ctx, finalId, surface);
                                var jsInst = ctx.ToJsInstanceObject(inst);
                                h.Set("instance", jsInst);
                                initial = EvaluateRenderBlocksLocked(ctx, renderFn, new JsValue[] { jsInst, h });
                            }
                        }
                        if (initial.Count > 0)
                            surface.Update(initial);
                    }
                    return surface.HostControl;
                }
            });

            return new JsString(finalId);
        }));

        uiObj.Set("addInstanceAction", ctx.HostFn("addInstanceAction", (_, args) =>
        {
            if (JsPluginInstance.ArgAt(args, 0) is not ObjectInstance opts)
                return JsValue.Undefined;

            var id = JsPluginInstance.ReadJsString(opts.Get("id")) ?? string.Empty;
            var title = JsPluginInstance.ReadJsString(opts.Get("title")) ?? id;
            var cb = opts.Get("run");
            if (cb.IsUndefined()) cb = opts.Get("handler");
            if (cb.IsUndefined()) cb = opts.Get("onClick");
            if (string.IsNullOrWhiteSpace(title) || JsPluginInstance.IsNullOrUndef(cb))
                return JsValue.Undefined;

            var finalId = string.IsNullOrWhiteSpace(id) ? JsPluginRuntime.SanitizeFallbackId(title) : id;
            var placeStr = (JsPluginInstance.ReadJsString(opts.Get("placement")) ?? "overview").Trim().ToLowerInvariant();
            var placement = placeStr is "mods" or "modstoolbar"
                ? InstanceActionPlacement.ModsToolbar
                : InstanceActionPlacement.OverviewToolbar;
            var order = opts.Get("order").IsNumber() ? (int)opts.Get("order").AsNumber() : 100;
            var visibleFn = opts.Get("isVisible");

            ctx.Host.RegisterInstanceAction(new PluginInstanceActionDescriptor
            {
                Id = finalId,
                Title = title,
                Placement = placement,
                Order = order,
                IsVisible = JsPluginInstance.IsNullOrUndef(visibleFn) ? null : inst =>
                {
                    lock (ctx.EngineLock)
                    {
                        if (ctx.IsDisposed) return false;
                        try
                        {
                            return ctx.ExecuteWhileHoldingLock(() =>
                                TypeConverter.ToBoolean(ctx.Engine.Call(visibleFn, new JsValue[] { ctx.ToJsInstanceObject(inst) })));
                        }
                        catch (Exception ex)
                        {
                            ctx.ReportRuntimeError(ex);
                            return false;
                        }
                    }
                },
                ExecuteAsync = inst => Task.Run(() =>
                {
                    lock (ctx.EngineLock)
                    {
                        if (ctx.IsDisposed) return;
                        try
                        {
                            ctx.ExecuteWhileHoldingLock(() =>
                                ctx.Engine.Call(cb, new JsValue[] { ctx.ToJsInstanceObject(inst) }));
                        }
                        catch (Exception ex)
                        {
                            ctx.ReportRuntimeError(ex);
                        }
                    }
                })
            });

            return new JsString(finalId);
        }));

        uiObj.Set("removeSlot", ctx.HostFn("removeSlot", (_, args) =>
        {
            var idArg = JsPluginInstance.ArgAt(args, 0);
            if (!JsPluginInstance.IsNullOrUndef(idArg))
                ctx.Host.UnregisterUiSlot(idArg.ToString());
            return JsValue.Undefined;
        }));
    }

    private static JsObject BuildSurfaceHandleObject(JsPluginInstance ctx, string slotId, PluginDeclarativeSurface surface)
    {
        var handle = new JsObject(ctx.Engine);
        handle.Set("id", slotId);
        handle.Set("update", ctx.HostFn("update", (_, fnArgs) =>
        {
            var blocks = ParseUiBlocksSafe(ctx, JsPluginInstance.ArgAt(fnArgs, 0));
            surface.Update(blocks);
            return JsValue.Undefined;
        }));
        handle.Set("setTitle", ctx.HostFn("setTitle", (_, fnArgs) =>
        {
            var titleArg = JsPluginInstance.ArgAt(fnArgs, 0);
            if (!JsPluginInstance.IsNullOrUndef(titleArg))
                ctx.Host.UpdateSlotTitle(slotId, titleArg.ToString());
            return JsValue.Undefined;
        }));
        handle.Set("remove", ctx.HostFn("remove", (_, _) =>
        {
            ctx.Host.UnregisterUiSlot(slotId);
            return JsValue.Undefined;
        }));
        return handle;
    }

    private static IReadOnlyList<PluginUiBlock> EvaluateRenderBlocks(JsPluginInstance ctx, JsValue renderFn, JsValue[] args)
    {
        lock (ctx.EngineLock)
        {
            return ctx.IsDisposed ? Array.Empty<PluginUiBlock>() : EvaluateRenderBlocksLocked(ctx, renderFn, args);
        }
    }

    private static IReadOnlyList<PluginUiBlock> EvaluateRenderBlocksLocked(JsPluginInstance ctx, JsValue renderFn, JsValue[] args)
    {
        try
        {
            return ctx.ExecuteWhileHoldingLock(() =>
            {
                var res = ctx.Engine.Call(renderFn, args);
                return ParseUiBlocksSafe(ctx, res);
            });
        }
        catch (Exception ex)
        {
            ctx.ReportRuntimeError(ex);
            return Array.Empty<PluginUiBlock>();
        }
    }

    internal static IReadOnlyList<PluginUiBlock> ParseUiBlocksSafe(JsPluginInstance ctx, JsValue val)
    {
        if (JsPluginInstance.IsNullOrUndef(val) || !val.IsArray())
            return Array.Empty<PluginUiBlock>();

        var list = new List<PluginUiBlock>();
        foreach (var item in val.AsArray())
        {
            if (item is ObjectInstance obj)
                list.Add(ParseSingleUiBlock(ctx, obj));
        }
        return list;
    }

    private static PluginUiBlock ParseSingleUiBlock(JsPluginInstance ctx, ObjectInstance obj)
    {
        var id = JsPluginInstance.ReadJsString(obj.Get("id")) ?? string.Empty;
        var type = JsPluginInstance.ReadJsString(obj.Get("type")) ?? "text";
        var text = JsPluginInstance.ReadJsString(obj.Get("text")) ?? string.Empty;
        var subtitle = JsPluginInstance.ReadJsString(obj.Get("subtitle")) ?? JsPluginInstance.ReadJsString(obj.Get("description")) ?? string.Empty;
        var title = JsPluginInstance.ReadJsString(obj.Get("title")) ?? string.Empty;
        var label = JsPluginInstance.ReadJsString(obj.Get("label")) ?? string.Empty;
        var placeholder = JsPluginInstance.ReadJsString(obj.Get("placeholder")) ?? string.Empty;
        var style = JsPluginInstance.ReadJsString(obj.Get("style")) ?? "sub";
        var tone = JsPluginInstance.ReadJsString(obj.Get("tone")) ?? "neutral";
        var muted = !JsPluginInstance.IsNullOrUndef(obj.Get("muted")) && TypeConverter.ToBoolean(obj.Get("muted"));
        var disabled = !JsPluginInstance.IsNullOrUndef(obj.Get("disabled")) && TypeConverter.ToBoolean(obj.Get("disabled"));
        var indeterminate = !JsPluginInstance.IsNullOrUndef(obj.Get("indeterminate")) && TypeConverter.ToBoolean(obj.Get("indeterminate"));
        var minHeight = obj.Get("minHeight").IsNumber() ? obj.Get("minHeight").AsNumber() : 0.0;
        var maxHeight = obj.Get("maxHeight").IsNumber() ? obj.Get("maxHeight").AsNumber() : 0.0;

        var valProp = obj.Get("value");
        if (type.Equals("input", StringComparison.OrdinalIgnoreCase) || type.Equals("select", StringComparison.OrdinalIgnoreCase))
        {
            if (!JsPluginInstance.IsNullOrUndef(valProp) && string.IsNullOrEmpty(text))
                text = valProp.ToString();
        }

        bool boolVal = !JsPluginInstance.IsNullOrUndef(valProp) && TypeConverter.ToBoolean(valProp);
        double numVal = valProp.IsNumber() ? valProp.AsNumber() : 0.0;
        double maxVal = obj.Get("max").IsNumber() ? obj.Get("max").AsNumber() : 100.0;
        double spacing = obj.Get("spacing").IsNumber() ? obj.Get("spacing").AsNumber() : 8.0;
        var wrap = JsPluginInstance.IsNullOrUndef(obj.Get("wrap")) || TypeConverter.ToBoolean(obj.Get("wrap"));
        var compact = !JsPluginInstance.IsNullOrUndef(obj.Get("compact")) && TypeConverter.ToBoolean(obj.Get("compact"));
        var fill = !JsPluginInstance.IsNullOrUndef(obj.Get("fill")) && TypeConverter.ToBoolean(obj.Get("fill"));
        var consoleStyle = !JsPluginInstance.IsNullOrUndef(obj.Get("consoleStyle")) && TypeConverter.ToBoolean(obj.Get("consoleStyle"));
        var borderless = !JsPluginInstance.IsNullOrUndef(obj.Get("borderless")) && TypeConverter.ToBoolean(obj.Get("borderless"));
        var actionText = JsPluginInstance.ReadJsString(obj.Get("actionText")) ?? string.Empty;
        var justify = JsPluginInstance.ReadJsString(obj.Get("justify")) ?? string.Empty;
        var columnWidths = JsPluginInstance.ReadJsString(obj.Get("columnWidths")) ?? JsPluginInstance.ReadJsString(obj.Get("ratios")) ?? string.Empty;

        var options = new List<string>();
        if (obj.Get("options") is JsArray optArr)
        {
            foreach (var opt in optArr)
            {
                if (!JsPluginInstance.IsNullOrUndef(opt))
                    options.Add(opt.ToString());
            }
        }

        var items = new List<PluginUiListItem>();
        if (obj.Get("items") is JsArray itemsArr)
        {
            foreach (var el in itemsArr)
            {
                if (el is ObjectInstance itemObj)
                {
                    var itemCb = itemObj.Get("onClick");
                    var itemActionCb = itemObj.Get("onActionClick");
                    items.Add(new PluginUiListItem
                    {
                        Title = JsPluginInstance.ReadJsString(itemObj.Get("title")) ?? string.Empty,
                        Subtitle = JsPluginInstance.ReadJsString(itemObj.Get("subtitle")) ?? string.Empty,
                        RightText = JsPluginInstance.ReadJsString(itemObj.Get("rightText")) ?? string.Empty,
                        ActionText = JsPluginInstance.ReadJsString(itemObj.Get("actionText")) ?? string.Empty,
                        ActionStyle = JsPluginInstance.ReadJsString(itemObj.Get("actionStyle")) ?? "sub",
                        OnClick = JsPluginInstance.IsNullOrUndef(itemCb) ? null : ctx.UiCallbacks.Click(() => ctx.DispatchJsCallbackAsync(itemCb)),
                        OnActionClick = JsPluginInstance.IsNullOrUndef(itemActionCb) ? null : ctx.UiCallbacks.Click(() => ctx.DispatchJsCallbackAsync(itemActionCb))
                    });
                }
            }
        }

        var entries = new List<PluginUiKvEntry>();
        if (obj.Get("entries") is JsArray entriesArr)
        {
            foreach (var el in entriesArr)
            {
                if (el is ObjectInstance kvObj)
                {
                    entries.Add(new PluginUiKvEntry
                    {
                        Key = JsPluginInstance.ReadJsString(kvObj.Get("key")) ?? string.Empty,
                        Value = JsPluginInstance.ReadJsString(kvObj.Get("value")) ?? string.Empty,
                        Tone = JsPluginInstance.ReadJsString(kvObj.Get("tone")) ?? "neutral"
                    });
                }
            }
        }

        var children = ParseUiBlocksSafe(ctx, obj.Get("children"));
        var onClickVal = obj.Get("onClick");
        var onChangeVal = obj.Get("onChange");

        return new PluginUiBlock
        {
            Id = id,
            Type = type,
            Text = text,
            Subtitle = subtitle,
            Title = title,
            Label = label,
            Placeholder = placeholder,
            Style = style,
            Tone = tone,
            Muted = muted,
            IsEnabled = !disabled,
            IsIndeterminate = indeterminate,
            MinHeight = minHeight,
            MaxHeight = maxHeight,
            BoolValue = boolVal,
            NumberValue = numVal,
            MaxValue = maxVal,
            Spacing = spacing,
            Wrap = wrap,
            Compact = compact,
            Fill = fill,
            ConsoleStyle = consoleStyle,
            Borderless = borderless,
            ActionText = actionText,
            Justify = justify,
            ColumnWidths = columnWidths,
            Options = options,
            Items = items,
            Entries = entries,
            Children = children,
            OnClick = JsPluginInstance.IsNullOrUndef(onClickVal) ? null : ctx.UiCallbacks.Click(() => ctx.DispatchJsCallbackAsync(onClickVal)),
            OnChange = JsPluginInstance.IsNullOrUndef(onChangeVal) ? null : ctx.UiCallbacks.Change(v => ctx.DispatchJsCallbackAsync(onChangeVal, v))
        };
    }
}
