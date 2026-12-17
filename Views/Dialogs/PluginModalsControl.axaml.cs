using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Dialogs;

namespace ZenithLauncher.Views.Dialogs;

public partial class PluginModalsControl : UserControl
{
    private readonly HashSet<ScrollViewer> _attachedSmoothScrolls = new();
    private PluginModalCoordinator? _observedCoordinator;
    private double _lastModalWidth;
    private double _flipOldWidth;
    private double _flipOldHeight;
    private bool _pendingFlip;
    private int _widthRevealGeneration;

    public PluginModalsControl()
    {
        InitializeComponent();
        PluginModalBackdrop.SizeChanged += OnBackdropSizeChanged;
        PluginModalCard.LayoutUpdated += OnPluginModalCardLayoutUpdated;
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => UpdateAdaptiveModalBounds();
        DetachedFromVisualTree += (_, _) => DetachCoordinator();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        AttachCoordinator((DataContext as MainWindowViewModel)?.PluginModals);
        UpdateAdaptiveModalBounds();
    }

    private void AttachCoordinator(PluginModalCoordinator? coordinator)
    {
        if (ReferenceEquals(_observedCoordinator, coordinator))
            return;

        DetachCoordinator();
        _observedCoordinator = coordinator;
        if (_observedCoordinator != null)
        {
            _lastModalWidth = _observedCoordinator.ModalWidth;
            _observedCoordinator.PropertyChanged += OnCoordinatorPropertyChanged;
        }
    }

    private void DetachCoordinator()
    {
        if (_observedCoordinator != null)
        {
            _observedCoordinator.PropertyChanged -= OnCoordinatorPropertyChanged;
            _observedCoordinator = null;
        }
    }

    private void OnCoordinatorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PluginModalCoordinator.IsOpen))
        {
            _lastModalWidth = _observedCoordinator?.ModalWidth ?? 0;
            if (!(_observedCoordinator?.IsOpen ?? false))
                ResetCardCompositeState();
            UpdateAdaptiveModalBounds();
            return;
        }

        if (e.PropertyName == nameof(PluginModalCoordinator.ModalWidth))
        {
            double nextWidth = _observedCoordinator?.ModalWidth ?? 0;
            double oldW = PluginModalCard?.Bounds.Width ?? 0;
            double oldH = PluginModalCard?.Bounds.Height ?? 0;
            bool shouldFlip = (_observedCoordinator?.IsOpen ?? false)
                && _lastModalWidth > 0
                && oldW > 1.0
                && oldH > 1.0
                && Math.Abs(nextWidth - _lastModalWidth) > 1.0;
            _lastModalWidth = nextWidth;
            if (shouldFlip && ZenithMotion.IsEnabled)
            {
                _flipOldWidth = oldW;
                _flipOldHeight = oldH;
                _pendingFlip = true;
                _widthRevealGeneration++;
            }
            UpdateAdaptiveModalBounds();
            return;
        }

        if (e.PropertyName is nameof(PluginModalCoordinator.ModalMaxHeight)
            or nameof(PluginModalCoordinator.IsFixedHeight))
        {
            UpdateAdaptiveModalBounds();
        }
    }

    private void OnBackdropSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateAdaptiveModalBounds();
    }

    private void ResetCardCompositeState()
    {
        _pendingFlip = false;
        _widthRevealGeneration++;
        if (PluginModalCard == null)
            return;

        PluginModalCard.Transitions = null;
        PluginModalCard.Opacity = 1.0;
        if (PluginModalCard.RenderTransform is ScaleTransform scale)
        {
            scale.Transitions = null;
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
        }
    }

    private void OnPluginModalCardLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_pendingFlip || PluginModalCard == null || !ZenithMotion.IsEnabled)
        {
            _pendingFlip = false;
            return;
        }

        double newW = PluginModalCard.Bounds.Width;
        double newH = PluginModalCard.Bounds.Height;
        if (newW <= 1.0 || newH <= 1.0)
            return;

        _pendingFlip = false;
        double scaleX = Math.Clamp(_flipOldWidth / newW, 0.45, 1.35);
        double scaleY = Math.Clamp(_flipOldHeight / newH, 0.45, 1.35);
        TriggerCompositeFlipReveal(scaleX, scaleY);
    }

    private void TriggerCompositeFlipReveal(double startScaleX, double startScaleY)
    {
        if (PluginModalCard == null || !ZenithMotion.IsEnabled)
            return;

        int gen = ++_widthRevealGeneration;
        var scale = PluginModalCard.RenderTransform as ScaleTransform;
        if (scale == null)
        {
            scale = new ScaleTransform(1.0, 1.0);
            PluginModalCard.RenderTransform = scale;
        }

        PluginModalCard.Transitions = null;
        scale.Transitions = null;
        PluginModalCard.Opacity = 0.85;
        scale.ScaleX = startScaleX;
        scale.ScaleY = startScaleY;

        Dispatcher.UIThread.Post(() =>
        {
            if (gen != _widthRevealGeneration || PluginModalCard == null)
                return;

            var duration = TimeSpan.FromMilliseconds(220);
            var easing = new CubicEaseOut();
            PluginModalCard.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = easing }
            };
            scale.Transitions = new Transitions
            {
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = duration, Easing = easing },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = duration, Easing = easing }
            };

            PluginModalCard.Opacity = 1.0;
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
        }, DispatcherPriority.Render);
    }

    private void UpdateAdaptiveModalBounds()
    {
        if (PluginModalCard == null)
            return;

        double requestedW = _observedCoordinator?.ModalWidth ?? 560.0;
        double requestedH = _observedCoordinator?.ModalMaxHeight ?? 620.0;
        double availW = PluginModalBackdrop.Bounds.Width;
        double availH = PluginModalBackdrop.Bounds.Height;

        PluginModalCard.Width = availW > 120.0
            ? Math.Max(300.0, Math.Min(requestedW, availW - 32.0))
            : requestedW;
        double resolvedMaxH = availH > 120.0
            ? Math.Max(260.0, Math.Min(requestedH, availH - 28.0))
            : requestedH;
        PluginModalCard.MaxHeight = resolvedMaxH;
        PluginModalCard.Height = (_observedCoordinator?.IsFixedHeight ?? false) ? resolvedMaxH : double.NaN;
    }

    private void OnSmoothScrollLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not ScrollViewer sv || !_attachedSmoothScrolls.Add(sv)) return;
        SmoothScrollBehavior.Attach(sv, wheelStep: 68.0, damping: 16.0);
    }

    private void OnPluginModalBackdropPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (DataContext is MainWindowViewModel vm)
            vm.PluginModals.RequestBackdropClose();
    }

    private void OnPluginModalCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }
}
