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
    private int _widthRevealGeneration;

    public PluginModalsControl()
    {
        InitializeComponent();
        PluginModalBackdrop.SizeChanged += OnBackdropSizeChanged;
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
            bool shouldPulse = (_observedCoordinator?.IsOpen ?? false)
                && _lastModalWidth > 0
                && Math.Abs(nextWidth - _lastModalWidth) > 1.0;
            _lastModalWidth = nextWidth;
            UpdateAdaptiveModalBounds();
            if (shouldPulse)
                TriggerCompositeWidthReveal();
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

    private void TriggerCompositeWidthReveal()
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
        PluginModalCard.Opacity = 0.86;
        scale.ScaleX = 0.97;
        scale.ScaleY = 0.97;

        Dispatcher.UIThread.Post(() =>
        {
            if (gen != _widthRevealGeneration || PluginModalCard == null)
                return;

            var duration = TimeSpan.FromMilliseconds(180);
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
