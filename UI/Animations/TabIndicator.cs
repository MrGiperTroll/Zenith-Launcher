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
    private Rect _drawn, _from, _target;
    private long _start;
    private bool _scheduled;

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
                _drawn = _target = bounds;
                InvalidateVisual();
            }
            else if (bounds != _target)
            {
                _from = _drawn;
                _target = bounds;
                _start = Stopwatch.GetTimestamp();
                if (!_scheduled)
                {
                    _scheduled = true;
                    root.RequestAnimationFrame(Step);
                }
            }
            return;
        }
    }

    private void Step(TimeSpan _)
    {
        _scheduled = false;
        if (_drawn == _target) return;
        double t = Math.Min(1, Stopwatch.GetElapsedTime(_start).TotalMilliseconds / 245);
        if (t < 1 && TopLevel.GetTopLevel(this) is { } root)
        {
            double p = 1 - Math.Pow(1 - t, 3);
            _drawn = new Rect(_from.TopLeft + (_target.TopLeft - _from.TopLeft) * p,
                _from.BottomRight + (_target.BottomRight - _from.BottomRight) * p);
            _scheduled = true;
            root.RequestAnimationFrame(Step);
        }
        else _drawn = _target;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_drawn.Width > 0) context.DrawRectangle(Fill, null, _drawn, Radius, Radius);
    }
}
