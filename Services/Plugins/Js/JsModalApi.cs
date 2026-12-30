using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins.Ui;

namespace ZenithLauncher.Services.Plugins.Js;

internal static class JsModalApi
{
    private sealed class JsModalSession
    {
        private readonly object _sync = new();
        private readonly JsPluginInstance _ctx;
        private readonly JsValue _jsHandle;
        private PluginDeclarativeSurface? _surface;
        private IPluginModalHandle? _nativeHandle;
        private IReadOnlyList<PluginUiBlock> _pendingBlocks;
        private IReadOnlyList<PluginModalActionDescriptor> _pendingActions;
        private string? _pendingTitle;
        private string? _pendingSubtitle;
        private double? _pendingWidth;
        private double? _pendingMaxHeight;
        private bool? _pendingCanClose;
        private bool _closeRequested;
        private string? _pendingCloseActionId;
        private object? _pendingClosePayload;

        public JsModalSession(
            JsPluginInstance ctx,
            JsValue jsHandle,
            IReadOnlyList<PluginUiBlock> initialBlocks,
            IReadOnlyList<PluginModalActionDescriptor> initialActions)
        {
            _ctx = ctx;
            _jsHandle = jsHandle;
            _pendingBlocks = initialBlocks;
            _pendingActions = initialActions;
        }

        public Control? BuildContent(IPluginModalHandle handle)
        {
            PluginDeclarativeSurface surface;
            string? title;
            string? subtitle;
            double? width;
            double? maxHeight;
            bool? canClose;
            IReadOnlyList<PluginModalActionDescriptor> actions;
            bool closeEarly;
            string? closeId;
            object? closePayload;

            lock (_sync)
            {
                _nativeHandle = handle;
                _surface = new PluginDeclarativeSurface(_pendingBlocks);
                surface = _surface;
                title = _pendingTitle;
                subtitle = _pendingSubtitle;
                width = _pendingWidth;
                maxHeight = _pendingMaxHeight;
                canClose = _pendingCanClose;
                actions = _pendingActions;
                closeEarly = _closeRequested;
                closeId = _pendingCloseActionId;
                closePayload = _pendingClosePayload;
            }

            if (title != null || subtitle != null)
                handle.UpdateHeader(title, subtitle);
            if (width.HasValue || maxHeight.HasValue)
                handle.UpdateSize(width, maxHeight);
            if (canClose.HasValue)
                handle.SetCanClose(canClose.Value);
            handle.UpdateActions(actions);

            if (closeEarly)
                handle.Close(closeId, closePayload);

            return surface.HostControl;
        }

        public void ApplyUpdate(
            string? title,
            string? subtitle,
            double? width,
            double? maxHeight,
            bool? canClose,
            IReadOnlyList<PluginUiBlock>? blocks,
            IReadOnlyList<PluginModalActionDescriptor>? actions)
        {
            IPluginModalHandle? native;
            PluginDeclarativeSurface? surface;

            lock (_sync)
            {
                if (title != null)
                    _pendingTitle = title;
                if (subtitle != null)
                    _pendingSubtitle = subtitle;
                if (width.HasValue)
                    _pendingWidth = width;
                if (maxHeight.HasValue)
                    _pendingMaxHeight = maxHeight;
                if (canClose.HasValue)
                    _pendingCanClose = canClose;
                if (blocks != null)
                    _pendingBlocks = blocks;
                if (actions != null)
                    _pendingActions = actions;

                native = _nativeHandle;
                surface = _surface;
            }

            if (native != null && (title != null || subtitle != null))
                native.UpdateHeader(title, subtitle);
            if (native != null && (width.HasValue || maxHeight.HasValue))
                native.UpdateSize(width, maxHeight);
            if (native != null && canClose.HasValue)
                native.SetCanClose(canClose.Value);
            if (native != null && actions != null)
                native.UpdateActions(actions);
            if (blocks != null)
                surface?.Update(blocks);
        }

        public void RequestClose(string? actionId, object? payload)
        {
            IPluginModalHandle? native;
            lock (_sync)
            {
                _closeRequested = true;
                _pendingCloseActionId = actionId;
                _pendingClosePayload = payload;
                native = _nativeHandle;
            }

            native?.Close(actionId, payload);
        }
    }

    public static void Attach(JsPluginInstance ctx, JsObject uiObj)
    {
        uiObj.Set("showModal", ctx.HostFn("showModal", (_, args) => ShowModal(ctx, args)));
    }

    private static JsValue ShowModal(JsPluginInstance ctx, JsValue[] args)
    {
        var modalService = ctx.Host.GetService<IPluginModalService>();
        if (modalService == null)
            throw new JavaScriptException(ctx.Engine.Intrinsics.Error, "Plugin modal service is unavailable.");

        var opts = JsPluginInstance.ArgAt(args, 0) as ObjectInstance
            ?? throw new JavaScriptException(ctx.Engine.Intrinsics.Error, "showModal(options) expects an options object.");

        var title = JsPluginInstance.ReadJsString(opts.Get("title")) ?? ctx.Manifest.Name;
        var subtitle = JsPluginInstance.ReadJsString(opts.Get("subtitle"));
        var width = opts.Get("width").IsNumber() ? opts.Get("width").AsNumber() : 540.0;
        var maxHeight = opts.Get("maxHeight").IsNumber() ? opts.Get("maxHeight").AsNumber() : 640.0;
        var showClose = JsPluginInstance.IsNullOrUndef(opts.Get("showCloseButton")) || TypeConverter.ToBoolean(opts.Get("showCloseButton"));
        var closeBackdrop = JsPluginInstance.IsNullOrUndef(opts.Get("closeOnBackdrop")) || TypeConverter.ToBoolean(opts.Get("closeOnBackdrop"));
        var closeEscape = JsPluginInstance.IsNullOrUndef(opts.Get("closeOnEscape")) || TypeConverter.ToBoolean(opts.Get("closeOnEscape"));
        var fixedHeight = !JsPluginInstance.IsNullOrUndef(opts.Get("fixedHeight")) && TypeConverter.ToBoolean(opts.Get("fixedHeight"));
        var disableOuterScroll = !JsPluginInstance.IsNullOrUndef(opts.Get("disableOuterScroll")) && TypeConverter.ToBoolean(opts.Get("disableOuterScroll"));
        var onCloseFn = opts.Get("onClose");

        var handleObj = new JsObject(ctx.Engine);
        var resultPromise = ctx.Engine.Advanced.RegisterPromise();
        var initialBlocks = JsUiAndEventsApi.ParseUiBlocksSafe(ctx, opts.Get("blocks"));
        var initialActions = ParseModalActions(ctx, opts.Get("actions"), handleObj);

        var session = new JsModalSession(ctx, handleObj, initialBlocks, initialActions);

        handleObj.Set("update", new ClrFunction(ctx.Engine, "update", (_, updateArgs) =>
        {
            var arg = JsPluginInstance.ArgAt(updateArgs, 0);
            if (arg.IsArray())
            {
                var updatedBlocks = JsUiAndEventsApi.ParseUiBlocksSafe(ctx, arg);
                session.ApplyUpdate(title: null, subtitle: null, width: null, maxHeight: null, canClose: null, updatedBlocks, actions: null);
                return JsValue.Undefined;
            }

            if (arg is ObjectInstance updObj)
            {
                var nextTitle = JsPluginInstance.ReadJsString(updObj.Get("title"));
                var nextSub = JsPluginInstance.ReadJsString(updObj.Get("subtitle"));
                var widthVal = updObj.Get("width");
                double? nextWidth = widthVal.IsNumber() ? widthVal.AsNumber() : null;
                var maxHVal = updObj.Get("maxHeight");
                double? nextMaxH = maxHVal.IsNumber() ? maxHVal.AsNumber() : null;
                var canCloseVal = updObj.Get("canClose");
                bool? nextCanClose = JsPluginInstance.IsNullOrUndef(canCloseVal) ? null : TypeConverter.ToBoolean(canCloseVal);

                var blocksVal = updObj.Get("blocks");
                IReadOnlyList<PluginUiBlock>? nextBlocks = !JsPluginInstance.IsNullOrUndef(blocksVal) && blocksVal.IsArray()
                    ? JsUiAndEventsApi.ParseUiBlocksSafe(ctx, blocksVal)
                    : null;

                var actionsVal = updObj.Get("actions");
                IReadOnlyList<PluginModalActionDescriptor>? nextActions = !JsPluginInstance.IsNullOrUndef(actionsVal) && actionsVal.IsArray()
                    ? ParseModalActions(ctx, actionsVal, handleObj)
                    : null;

                session.ApplyUpdate(nextTitle, nextSub, nextWidth, nextMaxH, nextCanClose, nextBlocks, nextActions);
            }

            return JsValue.Undefined;
        }));

        handleObj.Set("close", new ClrFunction(ctx.Engine, "close", (_, closeArgs) =>
        {
            var actionId = JsPluginInstance.ReadJsString(JsPluginInstance.ArgAt(closeArgs, 0));
            var payloadArg = JsPluginInstance.ArgAt(closeArgs, 1);
            object? boxedPayload = JsPluginInstance.IsNullOrUndef(payloadArg)
                ? null
                : ctx.JsValueToJsonElement(payloadArg);

            session.RequestClose(actionId, boxedPayload);
            return JsValue.Undefined;
        }));

        handleObj.Set("result", resultPromise.Promise);

        var request = new PluginNativeModalRequest
        {
            Title = title,
            Subtitle = subtitle,
            Width = width,
            MaxHeight = maxHeight,
            ShowCloseButton = showClose,
            CloseOnBackdrop = closeBackdrop,
            CloseOnEscape = closeEscape,
            FixedHeight = fixedHeight,
            DisableOuterScroll = disableOuterScroll || fixedHeight,
            ContentFactory = session.BuildContent,
            Actions = initialActions
        };

        var modalTask = modalService.ShowModalControlAsync(request, ctx.Host.LifetimeToken);
        _ = modalTask.ContinueWith(t =>
        {
            lock (ctx.EngineLock)
            {
                if (ctx.IsDisposed)
                    return;

                try
                {
                    if (t.IsFaulted)
                    {
                        var errMsg = t.Exception?.GetBaseException().Message ?? "Modal failed";
                        ctx.ExecuteWhileHoldingLock(() =>
                        {
                            resultPromise.Reject(new JsString(errMsg));
                            ctx.Engine.Advanced.ProcessTasks();
                        });
                        return;
                    }

                    // The built-in coordinator normally returns a cancelled result. An
                    // alternate host may instead return a cancelled Task; both must
                    // settle the live JS handle and deliver the same onClose event.
                    var res = t.IsCanceled
                        ? new PluginModalResult { ClosedBy = PluginModalClosedBy.Cancelled }
                        : t.Result;
                    var resObj = ctx.ExecuteWhileHoldingLock(() =>
                    {
                        var obj = new JsObject(ctx.Engine);
                        obj.Set("actionId", res.ActionId == null ? JsValue.Null : new JsString(res.ActionId));
                        obj.Set("closedBy", ConvertClosedBy(res.ClosedBy));
                        obj.Set("cancelled", JsPluginInstance.ToJsBool(res.IsCancelled));
                        obj.Set("payload", res.Payload switch
                        {
                            null => JsValue.Null,
                            System.Text.Json.JsonElement elem => ctx.JsonElementToJsValue(elem),
                            _ => ctx.ClrToJsValue(res.Payload)
                        });
                        resultPromise.Resolve(obj);
                        return obj;
                    });

                    if (!JsPluginInstance.IsNullOrUndef(onCloseFn))
                    {
                        ctx.ExecuteWhileHoldingLock(() => ctx.Engine.Call(onCloseFn, new JsValue[] { resObj }));
                    }
                    ctx.ExecuteWhileHoldingLock(() => ctx.Engine.Advanced.ProcessTasks());
                }
                catch (Exception ex)
                {
                    ctx.ReportRuntimeError(ex);
                }
            }
        }, TaskScheduler.Default);

        return handleObj;
    }

    private static IReadOnlyList<PluginModalActionDescriptor> ParseModalActions(
        JsPluginInstance ctx,
        JsValue val,
        JsValue handleObj)
    {
        if (JsPluginInstance.IsNullOrUndef(val) || !val.IsArray())
            return Array.Empty<PluginModalActionDescriptor>();

        var list = new List<PluginModalActionDescriptor>();
        int idx = 0;
        foreach (var el in val.AsArray())
        {
            if (el is not ObjectInstance obj)
                continue;

            var id = JsPluginInstance.ReadJsString(obj.Get("id")) ?? $"action_{idx}";
            var text = JsPluginInstance.ReadJsString(obj.Get("text")) ?? id;
            var style = JsPluginInstance.ReadJsString(obj.Get("style")) ?? "sub";
            var align = JsPluginInstance.ReadJsString(obj.Get("align")) ?? "right";
            var disabledVal = obj.Get("disabled");
            var isEnabled = JsPluginInstance.IsNullOrUndef(disabledVal) || !TypeConverter.ToBoolean(disabledVal);
            var closesVal = obj.Get("closesModal");
            var closesModal = JsPluginInstance.IsNullOrUndef(closesVal) || TypeConverter.ToBoolean(closesVal);
            var onClick = obj.Get("onClick");

            list.Add(new PluginModalActionDescriptor
            {
                Id = id,
                Text = text,
                Style = style,
                Align = align,
                IsEnabled = isEnabled,
                ClosesModal = closesModal,
                OnClick = JsPluginInstance.IsNullOrUndef(onClick)
                    ? null
                    : _ => ctx.InvokeJsCallbackMaybePromiseAsync(onClick, handleObj)
            });

            idx++;
        }

        return list;
    }

    private static string ConvertClosedBy(PluginModalClosedBy closedBy) => closedBy switch
    {
        PluginModalClosedBy.Action => "action",
        PluginModalClosedBy.CloseButton => "closeButton",
        PluginModalClosedBy.Backdrop => "backdrop",
        PluginModalClosedBy.Escape => "escape",
        PluginModalClosedBy.PluginCall => "pluginCall",
        PluginModalClosedBy.PluginUnloaded => "pluginUnloaded",
        _ => "cancelled"
    };
}
