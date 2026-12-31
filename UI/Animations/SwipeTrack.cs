using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ZenithLauncher.Controls;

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
    private MotionSpring _seam;
    private MotionFrameClock _clock;
    private int _direction, _pendingDirection;
    private readonly double _baseFrequency;
    private double _frequency, _damping;
    private const double BouncePixels = 5.5;
    private const double BounceSafetyPixels = 8;
    private double _bounceSafety = BounceSafetyPixels;
    private bool _scheduled, _arrived;
    internal double SeamVelocity => _seam.Velocity;
    private Action<TimeSpan>? _frame;

    private Action? _afterTransition, _afterArrival;

    // Expose the active/mostly visible pane immediately at its first arrival.
    // Cleanup still waits for the full spring, including the subtle rebound.
    public void AfterArrival(Action action)
    {
        if (_outgoing == null || _arrived) action();
        else _afterArrival += action;
    }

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
        _baseFrequency = SpatialMotionProfile.Frequency;
        host.Classes.Add("swipeViewport");
        host.ClipToBounds = true;
        host.SizeChanged += (_, _) => Position();
        host.AttachedToVisualTree += (_, _) => ZenithMotion.MotionConfigChanged += CheckEnabled;
        host.DetachedFromVisualTree += (_, _) =>
        {
            ZenithMotion.MotionConfigChanged -= CheckEnabled;
            CompleteImmediately();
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

    /// <summary>Stop a disabled or detached host at the latest requested page immediately.</summary>
    private void CompleteImmediately()
    {
        _frame = null;
        _scheduled = false;
        Finish();
    }

    private void CheckEnabled()
    {
        if (!ZenithMotion.IsCategoryEnabled(_category))
        {
            _host.Classes.Set("swipeRestoring", false);
            CompleteImmediately();
        }
    }

    private void Hide(Control page)
    {
        page.IsVisible = false;
        page.IsHitTestVisible = true;
        Move(page, 0);
        Retired?.Invoke(page);
    }

    public void Show(Control next, int direction = 0, bool animate = true) => ShowCore(next, direction, animate, 0);

    private void ShowCore(Control next, int direction, bool animate, double incomingVelocity)
    {
        if (ReferenceEquals(next, _pending ?? _current)) return;
        _arrived = false;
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
            AimAtRest();
            return;
        }

        // A new destination requested while one pane is fully offscreen can
        // use the already visible pane, including its tiny rebound bias and velocity.
        // No visible third panel is required and the rebound never teleports to rest.
        double startBias = 0;
        if (_outgoing != null && _outgoing != next && _seam.Value * _direction >= 0.9999)
        {
            startBias = _seam.Value - _direction;
            incomingVelocity = _seam.Velocity;
            Hide(_current);
            _current = _outgoing;
            _current.IsHitTestVisible = true;
            _outgoing = null;
        }
        else if (_outgoing != null && _outgoing != next && _seam.Value * _direction < 0)
        {
            startBias = _seam.Value;
            incomingVelocity = _seam.Velocity;
            Hide(_outgoing);
            _outgoing = null;
        }

        if (_outgoing == next)
        {
            // Reverse at the last displayed position, including after a resize.
            (_current, _outgoing) = (_outgoing, _current);
            _seam.Shift(-_direction);
            _direction = -_direction;
        }
        else if (_outgoing != null)
        {
            // A third destination cannot replace either visible half. Complete
            // this seam quickly and coalesce further requests to the latest one.
            _pending = next;
            _pendingDirection = direction;
            _current.IsHitTestVisible = false;
            // The visible halves must remain attached. For onward navigation, drive
            // the seam a little beyond rest and transfer its velocity at the edge.
            // A destination in the other direction instead accelerates toward rest.
            var toward = direction != 0 ? Math.Sign(direction) : _direction;
            _frequency = Math.Max(_baseFrequency * 1.12, SpatialMotionProfile.FastFrequency);
            _damping = 0.84;
            _seam.Retarget(toward == _direction ? -0.16 * _direction : 0);
            return;
        }
        else
        {
            _direction = direction != 0 ? Math.Sign(direction) :
                _host.Children.IndexOf(next) > _host.Children.IndexOf(_current) ? 1 : -1;
            _outgoing = _current;
            _current = next;
            // Keep even opposite velocity when redirecting during rebound:
            // the adjacent panes briefly coast before the spring pulls them home.
            _seam.Reset(_direction + startBias, incomingVelocity);
            next.IsVisible = true;
            Entering?.Invoke(next);
        }
        _outgoing.IsHitTestVisible = false;
        next.IsHitTestVisible = true;
        _host.Classes.Set("swipeRestoring", false);
        _host.Classes.Set("swiping", true);
        AimAtRest();
        Position();
        if (!_scheduled)
        {
            _clock.Start(Stopwatch.GetTimestamp());
            _scheduled = true;
            Action<TimeSpan>? tick = null;
            tick = _ => { if (_frame == tick) Frame(); };
            _frame = tick;
            root.RequestAnimationFrame(_frame);
        }
    }

    private void AimAtRest()
    {
        // A short retarget has less distance to cover. Increase stiffness without
        // zeroing momentum or replacing the current position with a new easing.
        double distance = Math.Min(1, Math.Abs(_seam.Value));
        _frequency = _baseFrequency * (1 + 0.16 * (1 - distance));
        var width = Math.Max(1, _host.Bounds.Width);
        double inertia = ZenithMotion.InertiaFactor(_category);
        // Retargeting must not clip away a rebound already visible under the previous setting.
        double progress = _seam.Value * _direction;
        double alreadyOutside = Math.Max(0, Math.Max(-progress, progress - 1)) * width;
        _bounceSafety = Math.Max(BounceSafetyPixels * inertia, alreadyOutside);
        _damping = inertia <= 0 ? 1 : SpatialMotionProfile.Damping(Math.Min(0.03, BouncePixels * inertia / width));
        _seam.Retarget(0);
    }

    private void Frame()
    {
        _scheduled = false;
        if (_outgoing == null) return;
        if (TopLevel.GetTopLevel(_host) is not { } root || !_host.IsEffectivelyVisible)
        {
            Finish();
            return;
        }
        Advance(_clock.Tick(Stopwatch.GetTimestamp()));
        if (_outgoing != null && !_scheduled)
        {
            _scheduled = true;
            root.RequestAnimationFrame(_frame!);
        }
    }

    // Advancement is also exercised through a deterministic geometry test (not
    // by pretending headless timing is a real monitor performance measurement).
    internal void Advance(double seconds)
    {
        if (_outgoing == null || _current == null) return;
        _seam.Step(seconds, _frequency * ZenithMotion.SpeedFactor(_category), _damping);
        if (_pending != null && _seam.Value * _direction <= 0)
        {
            Finish(continueMotion: true, carryVelocity: _seam.Velocity);
            return;
        }

        // Spatial motion is allowed a light rebound. The viewport is filled with
        // its normal surface brush, so the narrow exposed outer gutter remains
        // the same background. Both panes stay one viewport width apart.
        double width = Math.Max(1, _host.Bounds.Width);
        double bounce = Math.Min(0.035, _bounceSafety / width);
        _seam.Clamp(Math.Min(0, _direction) - bounce, Math.Max(0, _direction) + bounce);
        // Present the actual destination on the first approach, not after
        // the final subpixel rebound. A superseded intermediate pane never
        // receives an arrival callback.
        Position();
        if (_pending == null && _seam.Value * _direction <= (_damping >= 0.9999 ? 1 / width : 0))
            Arrive();
        if (_seam.IsSettled(SpatialMotionProfile.SettlePosition / width, SpatialMotionProfile.SettleVelocity / width))
            Finish(continueMotion: true);
    }

    private void Position()
    {
        if (_outgoing == null || _current == null) return;
        double width = _host.Bounds.Width;
        double bounce = Math.Min(0.035, _bounceSafety / Math.Max(1, width));
        _seam.Clamp(Math.Min(0, _direction) - bounce, Math.Max(0, _direction) + bounce);
        // Keep fractional DIPs all the way to rest. Rounding to a device pixel
        // caused visible stepping in the rebound, followed by a 1–2 DIP snap.
        double x = width * _seam.Value;
        bool moved = Move(_current, x);
        moved |= Move(_outgoing, x - _direction * width);
        if (moved) SnowColliderRegistry.RequestSync();
    }

    private static bool Move(Control page, double x)
    {
        // RenderTransform keeps hit testing and collider geometry on exactly the
        // same frame; changing layout width/margin would also remeasure cards.
        if (page.RenderTransform is TranslateTransform translation)
        {
            if (translation.X == x) return false;
            translation.X = x;
            return true;
        }
        if (x == 0) return false;
        page.RenderTransform = new TranslateTransform(x, 0);
        return true;
    }

    private void Arrive()
    {
        if (_arrived) return;
        _arrived = true;
        // The gutter stays fixed and the thumb returns after the destination
        // first fills the viewport; it need not wait for the soft return tail.
        _host.Classes.Set("swipeRestoring", ZenithMotion.IsCategoryEnabled(_category));
        _host.Classes.Set("swiping", false);
        var after = _afterArrival;
        _afterArrival = null;
        after?.Invoke();
    }

    private void Finish(bool continueMotion = false, double carryVelocity = 0)
    {
        if (_outgoing == null || _current == null) return;
        var old = _outgoing;
        _outgoing = null;
        _seam.Reset(0);
        Move(_current, 0);
        _current.IsHitTestVisible = true;
        Hide(old);
        if (_pending is { } next)
        {
            _pending = null;
            ShowCore(next, _pendingDirection, continueMotion, carryVelocity);
        }
        if (_outgoing == null)
        {
            // The gutters stay measured throughout; scroll thumbs reappear at
            // their own final positions instead of moving across the viewport.
            Arrive();
            _host.Classes.Set("swipeRestoring", continueMotion && ZenithMotion.IsCategoryEnabled(_category));
            _host.Classes.Set("swiping", false);
            SnowColliderRegistry.RequestSync();
            var after = _afterTransition;
            _afterTransition = null;
            after?.Invoke();
        }
    }
}
