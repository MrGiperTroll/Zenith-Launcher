using System;
using System.Diagnostics;

namespace ZenithLauncher.UI.Animations;

/// <summary>
/// Analytic critically damped spring. Retargeting changes force, never the current
/// position or velocity. The exact solution is independent of refresh rate.
/// </summary>
internal struct MotionSpring
{
    public double Value { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; private set; }

    public void Reset(double value, double velocity = 0)
    {
        Value = Target = value;
        Velocity = velocity;
    }

    public void Retarget(double target) => Target = target;

    // The two-pane seam changes coordinate origin on reversal; physical velocity stays continuous.
    public void Shift(double delta) => Value += delta;

    public void Step(double seconds, double frequency)
    {
        if (seconds <= 0) return;
        double displacement = Value - Target;
        double coefficient = Velocity + frequency * displacement;
        double decay = Math.Exp(-frequency * seconds);
        Value = Target + (displacement + coefficient * seconds) * decay;
        Velocity = (Velocity - frequency * coefficient * seconds) * decay;
    }

    public bool IsSettled(double positionTolerance, double velocityTolerance) =>
        Math.Abs(Value - Target) <= positionTolerance && Math.Abs(Velocity) <= velocityTolerance;

    public void Clamp(double min, double max)
    {
        if (Value < min || Value > max)
        {
            double bound = Math.Clamp(Value, min, max);
            if ((Value < min && Velocity < 0) || (Value > max && Velocity > 0))
                Velocity = 0;
            Value = bound;
        }
    }
}

/// <summary>Use monotonic frame deltas; a slow mount must not consume all motion before first paint.</summary>
internal struct MotionFrameClock
{
    private long _last;
    private bool _first;

    public void Start(long timestamp)
    {
        _last = timestamp;
        _first = true;
    }

    public double Tick(long timestamp)
    {
        double elapsed = Stopwatch.GetElapsedTime(_last, timestamp).TotalSeconds;
        _last = timestamp;
        if (_first)
        {
            _first = false;
            return Math.Clamp(elapsed, 1.0 / 240.0, 1.0 / 60.0);
        }
        // Don't teleport after a blocked compositor callback; recover through visible frames.
        return Math.Clamp(elapsed, 0, 0.040);
    }
}
