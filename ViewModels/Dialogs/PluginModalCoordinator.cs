using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.ViewModels.Dialogs;

public sealed partial class PluginModalFooterButton : ObservableObject
{
    [ObservableProperty] private string _id = string.Empty;
    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private bool _isPrimary;
    [ObservableProperty] private bool _isDanger;
    [ObservableProperty] private bool _isSub = true;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private bool _closesModal = true;
    [ObservableProperty] private bool _isBusy;
    public bool IsLeft { get; init; }

    internal Func<IPluginModalHandle, Task>? Callback { get; init; }
    internal bool BaseEnabled { get; init; } = true;

    internal static PluginModalFooterButton FromDescriptor(PluginModalActionDescriptor descriptor)
    {
        var style = (descriptor.Style ?? "sub").Trim().ToLowerInvariant();
        var isPrimary = style == "primary";
        var isDanger = style == "danger";
        var isSub = !isPrimary && !isDanger;

        return new PluginModalFooterButton
        {
            Id = descriptor.Id ?? string.Empty,
            Text = descriptor.Text ?? string.Empty,
            IsPrimary = isPrimary,
            IsDanger = isDanger,
            IsSub = isSub,
            IsEnabled = descriptor.IsEnabled,
            BaseEnabled = descriptor.IsEnabled,
            ClosesModal = descriptor.ClosesModal,
            IsLeft = string.Equals(descriptor.Align, "left", StringComparison.OrdinalIgnoreCase),
            Callback = descriptor.OnClick
        };
    }
}

/// <summary>
/// Serializes and renders centered plugin modals inside PluginModalsControl with FIFO queueing,
/// live header/action updates, cancellation, and clean teardown when a plugin unloads.
/// </summary>
public sealed partial class PluginModalCoordinator : ObservableObject
{
    private sealed class ActiveModalEntry : IDisposable
    {
        public string ModalId { get; } = Guid.NewGuid().ToString("N");
        public string PluginId { get; init; } = string.Empty;
        public PluginNativeModalRequest Request { get; init; } = null!;
        public TaskCompletionSource<PluginModalResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenSource LinkedCts { get; init; } = null!;
        public CancellationTokenRegistration CancellationRegistration { get; set; }
        public ModalHandle Handle { get; init; } = null!;
        public bool CanClose { get; set; } = true;
        public bool CloseOnBackdrop { get; set; } = true;
        public bool CloseOnEscape { get; set; } = true;
        public bool Completed { get; set; }

        public void Dispose()
        {
            try { CancellationRegistration.Dispose(); } catch { }
            try { LinkedCts.Dispose(); } catch { }
        }
    }

    private sealed class ModalHandle : IPluginModalHandle
    {
        private readonly PluginModalCoordinator _owner;
        private ActiveModalEntry _entry = null!;

        public ModalHandle(PluginModalCoordinator owner) => _owner = owner;
        internal void Attach(ActiveModalEntry entry) => _entry = entry;

        public string ModalId => _entry.ModalId;
        public CancellationToken CancellationToken => _entry.LinkedCts.Token;

        public void UpdateHeader(string? title, string? subtitle = null)
        {
            PluginUiDispatch.Run(() =>
            {
                if (!ReferenceEquals(_owner._current, _entry))
                    return;

                if (title != null)
                {
                    _owner.Title = title;
                    _owner.HasTitle = !string.IsNullOrWhiteSpace(title);
                }

                if (subtitle != null)
                {
                    _owner.Subtitle = subtitle;
                    _owner.HasSubtitle = !string.IsNullOrWhiteSpace(subtitle);
                }
            });
        }

        public void UpdateSize(double? width = null, double? maxHeight = null)
        {
            PluginUiDispatch.Run(() =>
            {
                if (!ReferenceEquals(_owner._current, _entry))
                    return;

                if (width.HasValue && width.Value > 0)
                    _owner.ModalWidth = Math.Clamp(width.Value, 320, 960);
                if (maxHeight.HasValue && maxHeight.Value > 0)
                    _owner.ModalMaxHeight = Math.Clamp(maxHeight.Value, 260, 860);
            });
        }

        public void SetCanClose(bool canClose)
        {
            PluginUiDispatch.Run(() =>
            {
                _entry.CanClose = canClose;
                if (ReferenceEquals(_owner._current, _entry))
                    _owner.ShowCloseButton = canClose;
            });
        }

        public void UpdateActions(IReadOnlyList<PluginModalActionDescriptor> actions)
        {
            PluginUiDispatch.Run(() =>
            {
                if (!ReferenceEquals(_owner._current, _entry))
                    return;

                _owner.ApplyActions(actions);
            });
        }

        public void Close(string? actionId = null, object? payload = null)
        {
            PluginUiDispatch.Run(() =>
                _owner.DismissEntryOnUi(_entry, PluginModalClosedBy.PluginCall, actionId, payload));
        }
    }

    private readonly Queue<ActiveModalEntry> _queue = new();
    private ActiveModalEntry? _current;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeaderText))]
    [NotifyPropertyChangedFor(nameof(ShowFloatingCloseButton))]
    private bool _hasTitle;
    [ObservableProperty] private string? _subtitle;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeaderText))]
    [NotifyPropertyChangedFor(nameof(ShowFloatingCloseButton))]
    private bool _hasSubtitle;

    public bool HasHeaderText => HasTitle || HasSubtitle;
    public bool ShowFloatingCloseButton => !HasHeaderText && ShowCloseButton;
    [ObservableProperty] private double _modalWidth = 540;
    [ObservableProperty] private double _modalMaxHeight = 640;
    [ObservableProperty] private bool _isFixedHeight;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OuterScrollBarVisibility))]
    [NotifyPropertyChangedFor(nameof(OuterContentMargin))]
    private bool _disableOuterScroll;

    public ScrollBarVisibility OuterScrollBarVisibility => DisableOuterScroll ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
    public Thickness OuterContentMargin => DisableOuterScroll ? new Thickness(0) : new Thickness(0, 0, 10, 0);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFloatingCloseButton))]
    private bool _showCloseButton = true;
    [ObservableProperty] private bool _closeOnBackdrop = true;
    [ObservableProperty] private bool _closeOnEscape = true;
    [ObservableProperty] private Control? _activeContent;
    [ObservableProperty] private bool _hasActions;
    [ObservableProperty] private bool _hasLeftActions;
    [ObservableProperty] private bool _hasRightActions;

    public ObservableCollection<PluginModalFooterButton> Actions { get; } = new();
    public ObservableCollection<PluginModalFooterButton> LeftActions { get; } = new();
    public ObservableCollection<PluginModalFooterButton> RightActions { get; } = new();

    public IPluginModalService CreateScopedService(string pluginId, PluginLifecycleScope? scope = null)
    {
        return new ScopedPluginModalService(pluginId, this, scope);
    }

    public Task<PluginModalResult> ShowModalControlAsync(
        string pluginId,
        PluginNativeModalRequest request,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(request);

        var handle = new ModalHandle(this);
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var entry = new ActiveModalEntry
        {
            PluginId = pluginId,
            Request = request,
            LinkedCts = linkedCts,
            Handle = handle,
            CanClose = request.ShowCloseButton,
            CloseOnBackdrop = request.CloseOnBackdrop,
            CloseOnEscape = request.CloseOnEscape
        };
        handle.Attach(entry);

        if (ct.CanBeCanceled)
        {
            entry.CancellationRegistration = ct.Register(() =>
                PluginUiDispatch.Run(() =>
                    DismissEntryOnUi(entry, PluginModalClosedBy.Cancelled, actionId: null, payload: null)));
        }

        PluginUiDispatch.Run(() => EnqueueOrShowOnUi(entry));
        return entry.Completion.Task;
    }

    public void CloseModalsForPlugin(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
            return;

        PluginUiDispatch.Run(() =>
        {
            if (_queue.Count > 0)
            {
                var remaining = new Queue<ActiveModalEntry>(_queue.Count);
                while (_queue.Count > 0)
                {
                    var queued = _queue.Dequeue();
                    if (queued.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase))
                        CompleteAndDisposeEntry(queued, PluginModalClosedBy.PluginUnloaded, null, null);
                    else
                        remaining.Enqueue(queued);
                }

                while (remaining.Count > 0)
                    _queue.Enqueue(remaining.Dequeue());
            }

            if (_current != null && _current.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase))
                DismissEntryOnUi(_current, PluginModalClosedBy.PluginUnloaded, actionId: null, payload: null);
        });
    }

    [RelayCommand]
    public void RequestCloseButton()
    {
        if (_current == null || !_current.CanClose)
            return;

        DismissEntryOnUi(_current, PluginModalClosedBy.CloseButton, actionId: null, payload: null);
    }

    public void RequestBackdropClose()
    {
        if (_current == null || !IsOpen || !_current.CloseOnBackdrop)
            return;

        DismissEntryOnUi(_current, PluginModalClosedBy.Backdrop, actionId: null, payload: null);
    }

    public bool RequestEscapeClose()
    {
        if (_current == null || !IsOpen)
            return false;

        if (_current.CloseOnEscape)
            DismissEntryOnUi(_current, PluginModalClosedBy.Escape, actionId: null, payload: null);

        // Consume Escape while a plugin modal is open even when CloseOnEscape is false
        return true;
    }

    [RelayCommand]
    private async Task ExecuteActionAsync(PluginModalFooterButton? button)
    {
        var entry = _current;
        if (entry == null || button == null || button.IsBusy || !button.IsEnabled)
            return;

        if (button.Callback != null)
        {
            button.IsBusy = true;
            button.IsEnabled = false;
            try
            {
                await button.Callback(entry.Handle);
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[PluginModal] Action '{button.Id}' failed for '{entry.PluginId}': {ex.Message}");
            }
            finally
            {
                button.IsBusy = false;
                if (ReferenceEquals(_current, entry) && Actions.Contains(button))
                    button.IsEnabled = button.BaseEnabled;
            }
        }

        if (button.ClosesModal && ReferenceEquals(_current, entry))
            DismissEntryOnUi(entry, PluginModalClosedBy.Action, button.Id, payload: null);
    }

    private void EnqueueOrShowOnUi(ActiveModalEntry entry)
    {
        if (entry.Completed || entry.LinkedCts.IsCancellationRequested)
        {
            CompleteAndDisposeEntry(entry, PluginModalClosedBy.Cancelled, null, null);
            return;
        }

        if (_current == null)
        {
            PresentEntryOnUi(entry);
            return;
        }

        _queue.Enqueue(entry);
    }

    private void PresentEntryOnUi(ActiveModalEntry entry)
    {
        Control? content = null;
        try
        {
            content = entry.Request.ContentFactory?.Invoke(entry.Handle);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[PluginModal] ContentFactory failed for '{entry.PluginId}': {ex.Message}", ex);
            CompleteAndDisposeEntry(entry, PluginModalClosedBy.Cancelled, null, null);
            ShowNextQueuedOnUi();
            return;
        }

        _current = entry;
        Title = entry.Request.Title ?? string.Empty;
        HasTitle = !string.IsNullOrWhiteSpace(Title);
        Subtitle = entry.Request.Subtitle;
        HasSubtitle = !string.IsNullOrWhiteSpace(Subtitle);
        ModalWidth = Math.Clamp(entry.Request.Width > 0 ? entry.Request.Width : 540, 320, 960);
        ModalMaxHeight = Math.Clamp(entry.Request.MaxHeight > 0 ? entry.Request.MaxHeight : 640, 260, 860);
        IsFixedHeight = entry.Request.FixedHeight;
        DisableOuterScroll = entry.Request.DisableOuterScroll || entry.Request.FixedHeight;
        ShowCloseButton = entry.CanClose;
        CloseOnBackdrop = entry.CloseOnBackdrop;
        CloseOnEscape = entry.CloseOnEscape;
        ApplyActions(entry.Request.Actions);
        ActiveContent = content;
        IsOpen = true;
    }

    private void ApplyActions(IReadOnlyList<PluginModalActionDescriptor>? actions)
    {
        Actions.Clear();
        LeftActions.Clear();
        RightActions.Clear();
        if (actions != null)
        {
            foreach (var action in actions)
            {
                var btn = PluginModalFooterButton.FromDescriptor(action);
                Actions.Add(btn);
                if (btn.IsLeft)
                    LeftActions.Add(btn);
                else
                    RightActions.Add(btn);
            }
        }

        HasActions = Actions.Count > 0;
        HasLeftActions = LeftActions.Count > 0;
        HasRightActions = RightActions.Count > 0;
    }

    private void DismissEntryOnUi(
        ActiveModalEntry entry,
        PluginModalClosedBy closedBy,
        string? actionId,
        object? payload)
    {
        if (entry.Completed)
            return;

        if (!ReferenceEquals(_current, entry))
        {
            CompleteAndDisposeEntry(entry, closedBy, actionId, payload);
            return;
        }

        ClearCurrentModalUi();
        _current = null;
        CompleteAndDisposeEntry(entry, closedBy, actionId, payload);
        ShowNextQueuedOnUi();
    }

    private void ClearCurrentModalUi()
    {
        IsOpen = false;
        ActiveContent = null;
        Actions.Clear();
        LeftActions.Clear();
        RightActions.Clear();
        HasActions = false;
        HasLeftActions = false;
        HasRightActions = false;
        Title = string.Empty;
        HasTitle = false;
        Subtitle = null;
        HasSubtitle = false;
    }

    private void ShowNextQueuedOnUi()
    {
        while (_queue.Count > 0)
        {
            var next = _queue.Dequeue();
            if (next.Completed || next.LinkedCts.IsCancellationRequested)
            {
                CompleteAndDisposeEntry(next, PluginModalClosedBy.Cancelled, null, null);
                continue;
            }

            PresentEntryOnUi(next);
            return;
        }
    }

    private static void CompleteAndDisposeEntry(
        ActiveModalEntry entry,
        PluginModalClosedBy closedBy,
        string? actionId,
        object? payload)
    {
        if (entry.Completed)
            return;

        entry.Completed = true;
        entry.Completion.TrySetResult(new PluginModalResult
        {
            ClosedBy = closedBy,
            ActionId = actionId,
            Payload = payload
        });
        entry.Dispose();
    }

    private sealed class ScopedPluginModalService : IPluginModalService
    {
        private readonly string _pluginId;
        private readonly PluginModalCoordinator _coordinator;
        private readonly PluginLifecycleScope? _scope;

        public ScopedPluginModalService(string pluginId, PluginModalCoordinator coordinator, PluginLifecycleScope? scope)
        {
            _pluginId = pluginId;
            _coordinator = coordinator;
            _scope = scope;
        }

        public Task<PluginModalResult> ShowModalControlAsync(PluginNativeModalRequest request, CancellationToken ct = default)
        {
            if (_scope == null)
                return _coordinator.ShowModalControlAsync(_pluginId, request, ct);

            if (!ct.CanBeCanceled)
                return _coordinator.ShowModalControlAsync(_pluginId, request, _scope.LifetimeToken);

            var combined = CancellationTokenSource.CreateLinkedTokenSource(ct, _scope.LifetimeToken);
            return ShowWithLinkedDisposeAsync(request, combined);
        }

        public void CloseAllForPlugin() => _coordinator.CloseModalsForPlugin(_pluginId);

        private async Task<PluginModalResult> ShowWithLinkedDisposeAsync(
            PluginNativeModalRequest request,
            CancellationTokenSource linked)
        {
            try
            {
                return await _coordinator.ShowModalControlAsync(_pluginId, request, linked.Token);
            }
            finally
            {
                linked.Dispose();
            }
        }
    }
}
