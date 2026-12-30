using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace ZenithLauncher.UI.Animations;

/// <summary>Draws the header mark over the live shell, without changing its layout or focus.</summary>
public sealed class StartupMark : TemplatedControl
{
    // Split on the two inner corners of ZenithLogoGeometry, in its original view box.
    private static readonly Geometry Upper = Geometry.Parse("M280 300 H558 V401 L426 436 H280 Z");
    private static readonly Geometry Middle = Geometry.Parse("M280 435 H426 L557 399 V300 H740 V525 H622 L437 623 V700 H280 Z");
    private static readonly Geometry Lower = Geometry.Parse("M436 621 L622 524 H740 V700 H436 Z");

    private const double FlightStart = 2300;
    private const double Landing = FlightStart + 950;

    private Window? _window;
    private Path? _target;
    private bool _consumed;
    private TimeSpan? _start;
    private double _ms;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);

    private Action? _completed;

    internal static bool AllowsSystemMotion()
    {
        const uint getClientAreaAnimation = 0x1042;
        return !OperatingSystem.IsWindows() || !SystemParametersInfo(getClientAreaAnimation, 0, out int enabled, 0) || enabled != 0;
    }

    internal void PlayOnce(Window window, Path target, Action completed)
    {
        if (_consumed) return;
        _consumed = true;
        if (!ZenithMotion.IsCategoryEnabled(MotionCategory.Startup) ||
            window.WindowState == WindowState.Minimized || !AllowsSystemMotion())
        {
            completed();
            return;
        }

        _completed = completed;

        _window = window;
        _target = target;
        target.Opacity = 0;
        IsVisible = true;
        window.AddHandler(PointerPressedEvent, Interrupt, RoutingStrategies.Tunnel);
        window.AddHandler(KeyDownEvent, Interrupt, RoutingStrategies.Tunnel);
        window.AddHandler(PointerWheelChangedEvent, Interrupt, RoutingStrategies.Tunnel);
        window.Closed += Interrupt;
        ZenithMotion.MotionConfigChanged += CheckMotion;
        window.RequestAnimationFrame(Advance);
    }

    private void CheckMotion()
    {
        if (!ZenithMotion.IsCategoryEnabled(MotionCategory.Startup)) Finish();
    }

    private void Interrupt(object? sender, EventArgs args) => Finish();

    internal void Finish()
    {
        if (_window is not { } window) return;
        _window = null;
        window.RemoveHandler(PointerPressedEvent, Interrupt);
        window.RemoveHandler(KeyDownEvent, Interrupt);
        window.RemoveHandler(PointerWheelChangedEvent, Interrupt);
        window.Closed -= Interrupt;
        ZenithMotion.MotionConfigChanged -= CheckMotion;
        IsVisible = false;
        _target!.Opacity = 1;
        _target = null;
        var completed = _completed;
        _completed = null;
        if (window.IsVisible) completed?.Invoke();
    }

    private void Advance(TimeSpan now)
    {
        if (_window == null) return;
        _start ??= now;
        _ms = (now - _start.Value).TotalMilliseconds;
        if (_ms >= Landing || !_window.IsVisible)
        {
            Finish();
            return;
        }
        InvalidateVisual();
        _window.RequestAnimationFrame(Advance);
    }

    private double Progress(double from, double to) => Math.Clamp((_ms - from) / (to - from), 0, 1);

    private double Ease(double from, double to)
    {
        double t = Progress(from, to);
        return t * t * (3 - 2 * t);
    }

    public override void Render(DrawingContext context)
    {
        if (_target is not { Data: { } logo, Fill: { } accent } target) return;

        var size = Bounds.Size;
        using (context.PushOpacity(1 - Ease(2280, 2790)))
            context.FillRectangle(Background!, new Rect(size));

        // Work in logo coordinates. Re-evaluate the destination through the launcher's
        // layout scale so a DPI or window change never leaves a stale landing point.
        var bounds = logo.Bounds;
        var destination = target.TransformToVisual(this);
        if (destination == null) return;
        var slot = new Rect(target.Bounds.Size).TransformToAABB(destination.Value);
        double flight = Ease(FlightStart, Landing);
        double width = Math.Min(size.Width * .47, size.Height * .79);
        double scale = (width + (slot.Width - width) * flight) / bounds.Width;
        var center = new Rect(size).Center + (slot.Center - new Rect(size).Center) * flight;
        // Complete the turn just before landing so the mark settles face forward.
        double yaw = 2 * Math.PI * Ease(FlightStart, Landing - 90);
        double face = Math.Cos(yaw);
        double depth = Math.Sin(yaw) * bounds.Width * .065;
        var transform = Matrix.CreateTranslation(-bounds.Center.X, -bounds.Center.Y)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(center.X, center.Y);
        using var placement = context.PushTransform(transform);
        using var fade = context.PushOpacity(Ease(0, 680));

        if (_ms < 1200)
        {
            // The three slices enter from different edges, then lock into the original outline.
            double left = Math.Pow(1 - Progress(0, 1200), 3);
            double top = Math.Pow(1 - Progress(0, 980), 3);
            double bottom = Math.Pow(1 - Progress(90, 1100), 3);
            Slice(Upper, 130 * top, -210 * top);
            Slice(Middle, -420 * left, 55 * left);
            Slice(Lower, 90 * bottom, 250 * bottom);
            return;

            void Slice(Geometry section, double dx, double dy)
            {
                using var offset = context.PushTransform(Matrix.CreateTranslation(dx, dy));
                using var clip = context.PushGeometryClip(section);
                context.DrawGeometry(accent, null, logo);
            }
        }

        // Project a thin edge during the full turn, including both edge-on frames.
        double pivot = bounds.Center.X * (1 - face);
        if (Math.Abs(depth) > .1)
        {
            using var shade = context.PushOpacity(.65);
            for (int i = 1; i <= 16; i++)
            {
                using var edge = context.PushTransform(new Matrix(face, 0, 0, 1, pivot + depth * i / 16, 0));
                context.DrawGeometry(accent, null, logo);
            }
        }
        using var projection = context.PushTransform(new Matrix(face, 0, 0, 1, pivot, 0));
        context.DrawGeometry(accent, null, logo);

        if (Foreground is ISolidColorBrush light && _ms < 2260)
        {
            double sweep = Progress(1200, 2260) * 4 - 2.25;
            var clear = Color.FromArgb(0, light.Color.R, light.Color.G, light.Color.B);
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(sweep, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(sweep + 1.5, 1, RelativeUnit.Relative),
                GradientStops = { new(clear, 0), new(light.Color, .5), new(clear, 1) }
            };
            using var highlight = context.PushOpacity(.82);
            context.DrawGeometry(brush, null, logo);
        }
    }
}
