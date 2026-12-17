using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Dialogs;

namespace ZenithLauncher.Views.Dialogs;

public partial class PluginModalsControl : UserControl
{
    private readonly HashSet<ScrollViewer> _attachedSmoothScrolls = new();
    private PluginModalCoordinator? _observedCoordinator;

    public PluginModalsControl()
    {
        InitializeComponent();
        PluginModalBackdrop.SizeChanged += OnBackdropSizeChanged;
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) =>
        {
            UpdateWidthTransition();
            UpdateAdaptiveModalBounds();
        };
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
            _observedCoordinator.PropertyChanged += OnCoordinatorPropertyChanged;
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
        if (e.PropertyName is nameof(PluginModalCoordinator.ModalWidth)
            or nameof(PluginModalCoordinator.ModalMaxHeight)
            or nameof(PluginModalCoordinator.IsFixedHeight)
            or nameof(PluginModalCoordinator.IsOpen))
        {
            UpdateWidthTransition();
            UpdateAdaptiveModalBounds();
        }
    }

    private void OnBackdropSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateAdaptiveModalBounds();
    }

    private void UpdateWidthTransition()
    {
        if (PluginModalCard == null)
            return;

        bool animate = ZenithMotion.IsEnabled && (_observedCoordinator?.IsOpen ?? false);
        if (animate)
        {
            if (PluginModalCard.Transitions == null || PluginModalCard.Transitions.Count == 0)
            {
                PluginModalCard.Transitions = new Transitions
                {
                    new DoubleTransition
                    {
                        Property = WidthProperty,
                        Duration = TimeSpan.FromMilliseconds(220),
                        Easing = new CubicEaseOut()
                    }
                };
            }
        }
        else if (PluginModalCard.Transitions != null && PluginModalCard.Transitions.Count > 0)
        {
            PluginModalCard.Transitions = null;
        }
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
