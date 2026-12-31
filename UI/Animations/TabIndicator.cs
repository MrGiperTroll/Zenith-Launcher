using System;
using System.Collections.Specialized;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ZenithLauncher.UI.Animations;

/// <summary>Draw the selection behind the real buttons, without measuring them twice.</summary>
public sealed class TabIndicator : Decorator
{
    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<TabIndicator, IBrush?>(nameof(Fill));

    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public double Radius { get; set; } = 14;
    public MotionCategory Category { get; set; } = MotionCategory.InternalTabs;
    private Rect _drawn, _target;
    // Each degree of freedom follows a spring; no label geometry or layout is animated.
    private MotionSpring _centerX, _centerY, _width, _height;
    private MotionFrameClock _clock;
    private bool _scheduled, _springActive;
    private double _positionDamping = 0.75;
    private Action<TimeSpan>? _frame;
    internal Rect DrawnBounds => _drawn;

    static TabIndicator() => AffectsRender<TabIndicator>(FillProperty);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Child is Panel panel)
            foreach (var child in panel.Children) child.Classes.CollectionChanged += Changed;
        ZenithMotion.MotionConfigChanged += Resolve;
        Resolve();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Child is Panel panel)
            foreach (var child in panel.Children) child.Classes.CollectionChanged -= Changed;
        ZenithMotion.MotionConfigChanged -= Resolve;
        _frame = null;
        _scheduled = false;
        _springActive = false;
        _drawn = _target = default;
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        Resolve();
        return size;
    }

    private void Changed(object? sender, NotifyCollectionChangedEventArgs e) => Resolve();

    private void Resolve()
    {
        if (Child is not Panel panel) return;
        foreach (var button in panel.Children)
        {
            if (!button.IsVisible || !button.Classes.Contains("active") || button.Bounds.Width <= 0) continue;
            var bounds = button.Bounds.Translate(panel.Bounds.Position);
            if (_drawn.Width == 0 || !IsEffectivelyVisible || !ZenithMotion.IsCategoryEnabled(Category)
                || TopLevel.GetTopLevel(this) is not { } root)
            {
                Snap(bounds);
            }
            else if (bounds != _target)
            {
                // The selection is a spatial element, like Material's low-bouncy
                // spring. A long jump mustn't turn into a large desktop overshoot.
                var distance = Math.Max(Math.Abs(bounds.Center.X - _drawn.Center.X),
                    Math.Abs(bounds.Center.Y - _drawn.Center.Y));
                double inertia = ZenithMotion.InertiaFactor(Category);
                _positionDamping = inertia <= 0 ? 1 : SpatialMotionProfile.Damping(Math.Min(0.03, 1.4 * inertia / Math.Max(1, distance)));
                _target = bounds;
                _springActive = true;
                _centerX.Retarget(bounds.Center.X);
                _centerY.Retarget(bounds.Center.Y);
                _width.Retarget(bounds.Width);
                _height.Retarget(bounds.Height);
                if (!_scheduled)
                {
                    _clock.Start(Stopwatch.GetTimestamp());
                    _scheduled = true;
                    Action<TimeSpan>? tick = null;
                    tick = _ => { if (_frame == tick) Step(); };
                    _frame = tick;
                    root.RequestAnimationFrame(_frame);
                }
            }
            return;
        }
    }

    private void Snap(Rect bounds)
    {
        _drawn = _target = bounds;
        _frame = null;
        _scheduled = false;
        _springActive = false;
        _centerX.Reset(bounds.Center.X);
        _centerY.Reset(bounds.Center.Y);
        _width.Reset(bounds.Width);
        _height.Reset(bounds.Height);
        InvalidateVisual();
    }

    private void Step()
    {
        _scheduled = false;
        if (!_springActive) return;
        if (!IsEffectivelyVisible || !ZenithMotion.IsCategoryEnabled(Category) ||
            TopLevel.GetTopLevel(this) is not { } root)
        {
            Snap(_target);
            return;
        }
        Advance(_clock.Tick(Stopwatch.GetTimestamp()));
        if (_springActive)
        {
            _scheduled = true;
            root.RequestAnimationFrame(_frame!);
        }
    }

    internal void Advance(double seconds)
    {
        if (!_springActive) return;
        double speed = ZenithMotion.SpeedFactor(Category);
        double frequency = SpatialMotionProfile.Frequency * speed;
        _centerX.Step(seconds, frequency, _positionDamping);
        _centerY.Step(seconds, frequency, _positionDamping);
        // Let the center retain restrained inertia, but the tab size should
        // acquire the new dimensions promptly with no independent elastic swell.
        _width.Step(seconds, SpatialMotionProfile.FastFrequency * speed);
        _height.Step(seconds, SpatialMotionProfile.FastFrequency * speed);

        // Size is independent of position: a sharp reversal cannot invert the pill.
        _width.Clamp(1, double.PositiveInfinity);
        _height.Clamp(1, double.PositiveInfinity);
        if (Bounds.Width >= _width.Value)
            _centerX.Clamp(_width.Value / 2 - 3, Bounds.Width - _width.Value / 2 + 3);
        if (Bounds.Height >= _height.Value)
            _centerY.Clamp(_height.Value / 2 - 3, Bounds.Height - _height.Value / 2 + 3);
        if (_centerX.IsSettled(SpatialMotionProfile.SettlePosition, SpatialMotionProfile.SettleVelocity)
            && _centerY.IsSettled(SpatialMotionProfile.SettlePosition, SpatialMotionProfile.SettleVelocity)
            && _width.IsSettled(SpatialMotionProfile.SettlePosition, SpatialMotionProfile.SettleVelocity)
            && _height.IsSettled(SpatialMotionProfile.SettlePosition, SpatialMotionProfile.SettleVelocity))
        {
            Snap(_target);
            return;
        }
        var next = new Rect(_centerX.Value - _width.Value / 2, _centerY.Value - _height.Value / 2,
            _width.Value, _height.Value);
        if (next != _drawn)
        {
            _drawn = next;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        if (_drawn.Width > 0) context.DrawRectangle(Fill, null, _drawn, Radius, Radius);
    }
}
