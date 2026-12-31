using System;
using System.Diagnostics;

namespace ZenithLauncher.UI.Animations;

/// <summary>
/// Analytic spatial spring (critical or underdamped). Retargeting changes force, never the current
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

    public void Step(double seconds, double frequency, double damping = 1)
    {
        if (seconds <= 0) return;
        double displacement = Value - Target;
        if (damping >= 0.9999)
        {
            double coefficient = Velocity + frequency * displacement;
            double decay = Math.Exp(-frequency * seconds);
            Value = Target + (displacement + coefficient * seconds) * decay;
            Velocity = (Velocity - frequency * coefficient * seconds) * decay;
            return;
        }

        // Closed form of x'' + 2ζω x' + ω² x = 0, including inherited velocity.
        double attenuation = frequency * damping;
        double angular = frequency * Math.Sqrt(1 - damping * damping);
        double sine = Math.Sin(angular * seconds);
        double cosine = Math.Cos(angular * seconds);
        double multiplier = (Velocity + attenuation * displacement) / angular;
        double envelope = Math.Exp(-attenuation * seconds);
        Value = Target + (displacement * cosine + multiplier * sine) * envelope;
        Velocity = (Velocity * cosine - (attenuation * multiplier + angular * displacement) * sine) * envelope;
    }

    // Invert the underdamped first-peak formula, so a 4K desktop doesn't
    // amplify a mobile-style relative bounce into a huge physical displacement.
    internal static double DampingForOvershoot(double fraction)
    {
        double log = -Math.Log(Math.Clamp(fraction, 0.000001, 0.035));
        return Math.Clamp(log / Math.Sqrt(Math.PI * Math.PI + log * log), 0.74, 0.995);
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

/// <summary>Material 3 Expressive spatial springs; effect animations keep their existing no-bounce curves.</summary>
internal static class SpatialMotionProfile
{
    // Restrained, responsive desktop adaptation between the M3 default (380) and fast (800) spatial tokens.
    internal static readonly double DefaultFrequency = Math.Sqrt(720);
    internal static readonly double FastFrequency = Math.Sqrt(800);
    internal const double SettlePosition = 0.25; // DIP, not a normalized viewport fraction
    internal const double SettleVelocity = 4;   // DIP/second

#if ZENITH_MOTION_PREVIEW
    // Set only by the isolated preview entry point before any visual is created.
    internal static bool FastPreview { get; set; }
#else
    private const bool FastPreview = false;
#endif

    internal static double Frequency => FastPreview ? FastFrequency : DefaultFrequency;
    internal static double Damping(double overshoot)
        => Damping(overshoot, FastPreview);

    internal static double Damping(double overshoot, bool fast)
        => Math.Max(fast ? 0.6 : 0.82, MotionSpring.DampingForOvershoot(overshoot));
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
