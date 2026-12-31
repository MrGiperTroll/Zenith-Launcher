using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;

namespace ZenithLauncher.UI.Animations;

public static partial class ZenithMotion
{
    public static readonly AttachedProperty<bool> SelectedPageProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("SelectedPage", typeof(ZenithMotion));

    public static bool GetSelectedPage(Control page) => page.GetValue(SelectedPageProperty);
    public static void SetSelectedPage(Control page, bool value) => page.SetValue(SelectedPageProperty, value);
}

/// <summary>Two adjacent live panes share one frame clock and one normalized offset.</summary>
internal sealed class SwipeTrack
{
    private readonly Panel _host;
    private readonly MotionCategory _category;
    private Control? _current, _outgoing, _pending;
    private double _offset, _start;
    private int _direction, _pendingDirection;
    private long _started;
    private double _duration;
    private bool _scheduled;
    private Action<TimeSpan>? _frame;

    private Action? _afterTransition;

    public void AfterTransition(Action action)
    {
        if (_outgoing == null) action();
        else _afterTransition += action;
    }

    public event Action<Control>? Retired;
    public event Action<Control>? Entering;

    public SwipeTrack(Panel host, MotionCategory category = MotionCategory.InternalTabs, bool bind = true)
    {
        _host = host;
        _category = category;
        host.ClipToBounds = true;
        host.SizeChanged += (_, _) => Position();
        host.AttachedToVisualTree += (_, _) => ZenithMotion.MotionConfigChanged += CheckEnabled;
        host.DetachedFromVisualTree += (_, _) =>
        {
            ZenithMotion.MotionConfigChanged -= CheckEnabled;
            _frame = null;
            _scheduled = false;
            Finish();
        };
        foreach (var page in host.Children)
        {
            page.IsVisible = false;
            if (!bind) continue;
            page.PropertyChanged += (_, e) =>
            {
                if (e.Property == ZenithMotion.SelectedPageProperty && e.GetNewValue<bool>())
                    Show(page);
            };
            if (ZenithMotion.GetSelectedPage(page)) Show(page);
        }
    }

    private void CheckEnabled()
    {
        if (!ZenithMotion.IsCategoryEnabled(_category)) Finish();
    }

    private void Hide(Control page)
    {
        page.IsVisible = false;
        page.IsHitTestVisible = true;
        Move(page, 0);
        Retired?.Invoke(page);
    }

    public void Show(Control next, int direction = 0, bool animate = true)
    {
        if (ReferenceEquals(next, _pending ?? _current)) return;
        if (_pending != null)
        {
            var superseded = _pending;
            _pending = null;
            Hide(superseded);
        }
        var root = TopLevel.GetTopLevel(_host);
        if (!animate || _current == null || root == null || !_host.IsEffectivelyVisible ||
            _host.Bounds.Width <= 0 || !ZenithMotion.IsCategoryEnabled(_category))
        {
            Finish();
            if (_current != null && _current != next) Hide(_current);
            _current = next;
            next.IsVisible = true;
            Entering?.Invoke(next);
            return;
        }
        if (next == _current)
        {
            next.IsHitTestVisible = true;
            return;
        }

        if (_outgoing == next)
        {
            // Reverse at the last displayed position, including after a resize.
            (_current, _outgoing) = (_outgoing, _current);
            _offset -= _direction;
            _direction = -_direction;
        }
        else if (_outgoing != null)
        {
            // A third destination cannot replace either visible half. Complete
            // this seam quickly and coalesce further requests to the latest one.
            _pending = next;
            _pendingDirection = direction;
            _current.IsHitTestVisible = false;
            Start(85);
            return;
        }
        else
        {
            _direction = direction != 0 ? Math.Sign(direction) :
                _host.Children.IndexOf(next) > _host.Children.IndexOf(_current) ? 1 : -1;
            _outgoing = _current;
            _current = next;
            _offset = _direction;
            next.IsVisible = true;
            Entering?.Invoke(next);
        }
        _outgoing.IsHitTestVisible = false;
        next.IsHitTestVisible = true;
        Position();
        Start((_category == MotionCategory.InternalTabs ? 275 : 300) * Math.Sqrt(Math.Abs(_offset)));
        if (!_scheduled)
        {
            _scheduled = true;
            Action<TimeSpan>? tick = null;
            tick = _ => { if (_frame == tick) Frame(); };
            _frame = tick;
            root.RequestAnimationFrame(_frame);
        }
    }

    private void Start(double duration)
    {
        _started = 0;
        _duration = Math.Max(1, duration);
        _start = _offset;
    }

    private void Frame()
    {
        _scheduled = false;
        if (_outgoing == null) return;
        // Lazy views may need a layout pass before their first frame.
        if (_started == 0) _started = Stopwatch.GetTimestamp();
        double t = Stopwatch.GetElapsedTime(_started).TotalMilliseconds / _duration;
        if (t >= 1 || TopLevel.GetTopLevel(_host) is not { } root || !_host.IsEffectivelyVisible)
        {
            Finish(continueMotion: true);
            return;
        }
        _offset = _start * (1 - t) * (1 - t) * (1 + t);
        Position();
        _scheduled = true;
        root.RequestAnimationFrame(_frame!);
    }

    private void Position()
    {
        if (_outgoing == null || _current == null) return;
        double width = _host.Bounds.Width;
        double scale = TopLevel.GetTopLevel(_host)?.RenderScaling ?? 1;
        double x = Math.Round(width * _offset * scale) / scale;
        Move(_current, x);
        Move(_outgoing, x - _direction * width);
    }

    private static void Move(Control page, double x)
    {
        if (ElementComposition.GetElementVisual(page) is { } visual)
            visual.Translation = new Vector3D(x, 0, 0);
    }

    private void Finish(bool continueMotion = false)
    {
        if (_outgoing == null || _current == null) return;
        var old = _outgoing;
        _outgoing = null;
        Move(_current, 0);
        _current.IsHitTestVisible = true;
        Hide(old);
        if (_pending is { } next)
        {
            _pending = null;
            Show(next, _pendingDirection, continueMotion);
        }
        if (_outgoing == null)
        {
            var after = _afterTransition;
            _afterTransition = null;
            after?.Invoke();
        }
    }
}
