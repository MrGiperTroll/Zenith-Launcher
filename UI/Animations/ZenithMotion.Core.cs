using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ZenithLauncher.UI.Animations;

public static partial class ZenithMotion
{
    private static void RunWhenReady(
        Control target,
        MotionTrack track,
        uint gen,
        bool needsBounds,
        Action<Control, CompositionVisual> onReady)
    {
        bool IsSizeSatisfied() => !needsBounds || (target.Bounds.Width > 0 && target.Bounds.Height > 0);

        bool IsReadyNow() =>
            target.IsAttachedToVisualTree() &&
            target.IsVisible &&
            target.IsEffectivelyVisible &&
            IsSizeSatisfied();

        if (IsReadyNow())
        {
            var comp = ElementComposition.GetElementVisual(target);
            if (comp != null)
            {
                onReady(target, comp);
                return;
            }
        }

        EventHandler<VisualTreeAttachmentEventArgs>? onAttached = null;
        EventHandler<VisualTreeAttachmentEventArgs>? onDetached = null;
        EventHandler? onLayoutUpdated = null;
        EventHandler<AvaloniaPropertyChangedEventArgs>? onPropChanged = null;
        Action? detachAction = null;

        void DetachHandlers()
        {
            target.AttachedToVisualTree -= onAttached;
            target.DetachedFromVisualTree -= onDetached;
            target.LayoutUpdated -= onLayoutUpdated;
            target.PropertyChanged -= onPropChanged;
            if (ReferenceEquals(track.CleanupPending, detachAction))
                track.CleanupPending = null;
        }

        detachAction = DetachHandlers;

        void TryComplete()
        {
            if (track.Generation != gen)
            {
                DetachHandlers();
                return;
            }

            if (!IsReadyNow())
                return;

            var comp = ElementComposition.GetElementVisual(target);
            if (comp == null) return;

            DetachHandlers();
            onReady(target, comp);
        }

        onAttached = (_, _) => TryComplete();
        onLayoutUpdated = (_, _) => TryComplete();
        onPropChanged = (_, ev) =>
        {
            if (ev.Property == Visual.IsVisibleProperty || ev.Property == Visual.BoundsProperty)
                TryComplete();
        };
        onDetached = (_, _) => DetachHandlers();

        track.CleanupPending = detachAction;
        target.AttachedToVisualTree += onAttached;
        target.LayoutUpdated += onLayoutUpdated;
        target.PropertyChanged += onPropChanged;
        target.DetachedFromVisualTree += onDetached;

        Dispatcher.UIThread.Post(TryComplete, DispatcherPriority.Loaded);
    }

    private static async Task FinishExitAfterAsync(
        Control target,
        MotionTrack track,
        Control? secondary,
        MotionTrack? secondaryTrack,
        uint gen,
        Compositor compositor,
        int durationMs)
    {
        try
        {
            await compositor.RequestCommitAsync();
            await Task.Delay(durationMs + 20);
        }
        catch
        {
            return;
        }

        void Complete()
        {
            if (track.Generation != gen || track.IsOpen)
                return;

            target.IsVisible = false;
            target.IsHitTestVisible = false;
            SnapToRest(target, track);
            if (secondary != null && secondaryTrack != null)
                SnapToRest(secondary, secondaryTrack);
        }

        if (Dispatcher.UIThread.CheckAccess())
            Complete();
        else
            Dispatcher.UIThread.Post(Complete);
    }

    private static void StartCompositeMotion(
        Control control,
        CompositionVisual comp,
        MotionTrack track,
        uint gen,
        int spatialMs,
        int opacityMs,
        Vector3D fromTranslation,
        Vector3D toTranslation,
        Vector3D fromScale,
        Vector3D toScale,
        double fromOpacity,
        double toOpacity,
        Easing spatialEasing,
        Easing opacityEasing,
        bool animateScale,
        bool animateTranslation)
    {
        comp.StopAnimation("Translation");
        comp.StopAnimation("Scale");
        comp.StopAnimation("Opacity");

        var compositor = comp.Compositor;
        int clampedSpatialMs = Math.Max(16, spatialMs);
        int clampedOpacityMs = Math.Max(16, opacityMs);

        track.StartTicks = Stopwatch.GetTimestamp();
        track.OpacityStartTicks = track.StartTicks;
        track.DurationMs = clampedSpatialMs;
        track.OpacityDurationMs = clampedOpacityMs;
        track.FromTranslation = fromTranslation;
        track.ToTranslation = toTranslation;
        track.FromScale = fromScale;
        track.ToScale = toScale;
        track.FromOpacity = fromOpacity;
        track.ToOpacity = toOpacity;
        track.SpatialCurve = t => spatialEasing.Ease(t);
        track.OpacityCurve = t => opacityEasing.Ease(t);
        track.IsAnimating = true;

        if (animateTranslation)
        {
            var transAnim = compositor.CreateVector3DKeyFrameAnimation();
            transAnim.Target = "Translation";
            transAnim.Duration = TimeSpan.FromMilliseconds(clampedSpatialMs);
            transAnim.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            transAnim.InsertKeyFrame(0f, fromTranslation);
            transAnim.InsertKeyFrame(1f, toTranslation, spatialEasing);
            comp.StartAnimation("Translation", transAnim);
        }
        else
        {
            comp.Translation = toTranslation;
        }

        if (animateScale)
        {
            var scaleAnim = compositor.CreateVector3DKeyFrameAnimation();
            scaleAnim.Target = "Scale";
            scaleAnim.Duration = TimeSpan.FromMilliseconds(clampedSpatialMs);
            scaleAnim.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            scaleAnim.InsertKeyFrame(0f, fromScale);
            scaleAnim.InsertKeyFrame(1f, toScale, spatialEasing);
            comp.StartAnimation("Scale", scaleAnim);
        }
        else
        {
            comp.Scale = toScale;
        }

        if (Math.Abs(fromOpacity - toOpacity) > 0.001)
        {
            StartOpacityFade(control, track, gen, clampedOpacityMs, fromOpacity, toOpacity, opacityEasing);
        }
        else
        {
            track.OpacityGeneration++;
            track.IsOpacityAnimating = false;
            control.Opacity = toOpacity;
        }

        _ = MarkAnimationSettledAsync(track, gen, Math.Max(clampedSpatialMs, clampedOpacityMs));
    }

    private static void StartOpacityFade(
        Control control,
        MotionTrack track,
        uint trackGen,
        int durationMs,
        double fromOpacity,
        double toOpacity,
        Easing easing)
    {
        uint opGen = ++track.OpacityGeneration;
        track.IsOpacityAnimating = true;

        control.Opacity = Math.Clamp(fromOpacity, 0.0, 1.0);

        var topLevel = TopLevel.GetTopLevel(control);
        if (topLevel == null)
        {
            track.IsOpacityAnimating = false;
            control.Opacity = Math.Clamp(toOpacity, 0.0, 1.0);
            return;
        }

        long startTicks = track.OpacityStartTicks;
        MotionCategory capturedCategory = track.Category;

        void Step(TimeSpan _)
        {
            if (track.Generation != trackGen || track.OpacityGeneration != opGen) return;
            if (!IsCategoryEnabled(capturedCategory))
            {
                track.IsOpacityAnimating = false;
                return;
            }

            var tl = TopLevel.GetTopLevel(control);
            if (tl == null)
            {
                track.IsOpacityAnimating = false;
                control.Opacity = Math.Clamp(toOpacity, 0.0, 1.0);
                return;
            }

            double elapsedMs = Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;
            double rawT = Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);

            if (rawT >= 1.0)
            {
                track.IsOpacityAnimating = false;
                control.Opacity = Math.Clamp(toOpacity, 0.0, 1.0);
                return;
            }

            double eased = easing.Ease(rawT);
            double nextOpacity = fromOpacity + (toOpacity - fromOpacity) * eased;
            control.Opacity = Math.Clamp(nextOpacity, 0.0, 1.0);
            tl.RequestAnimationFrame(Step);
        }

        topLevel.RequestAnimationFrame(Step);
    }

    private static async Task MarkAnimationSettledAsync(MotionTrack track, uint gen, int durationMs)
    {
        try
        {
            await Task.Delay(durationMs + 24);
        }
        catch
        {
            return;
        }

        void MarkDone()
        {
            if (track.Generation == gen)
                track.IsAnimating = false;
        }

        if (Dispatcher.UIThread.CheckAccess())
            MarkDone();
        else
            Dispatcher.UIThread.Post(MarkDone);
    }

    private static void SnapToRest(Control control, MotionTrack track)
    {
        track.IsAnimating = false;
        track.IsOpacityAnimating = false;
        track.OpacityGeneration++;
        CancelPending(track);

        control.Opacity = 1.0;

        var comp = control.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(control) : null;
        if (comp != null)
        {
            comp.StopAnimation("Translation");
            comp.StopAnimation("Scale");
            comp.StopAnimation("Opacity");
            comp.Translation = ZeroTranslation;
            comp.Scale = UnitScale;
            comp.Opacity = 1f;
        }
    }

    private static void SampleCurrent(MotionTrack track, out Vector3D translation, out Vector3D scale, out double opacity)
    {
        if (!track.IsAnimating || track.DurationMs <= 0)
        {
            translation = track.ToTranslation;
            scale = track.ToScale;
            opacity = track.ToOpacity;
            return;
        }

        double elapsedMs = Stopwatch.GetElapsedTime(track.StartTicks).TotalMilliseconds;
        double rawT = Math.Clamp(elapsedMs / track.DurationMs, 0.0, 1.0);
        double st = track.SpatialCurve(rawT);

        double opElapsedMs = Stopwatch.GetElapsedTime(track.OpacityStartTicks).TotalMilliseconds;
        double opRawT = track.OpacityDurationMs > 0 ? Math.Clamp(opElapsedMs / track.OpacityDurationMs, 0.0, 1.0) : 1.0;
        double ot = track.OpacityCurve(opRawT);

        translation = LerpVector(track.FromTranslation, track.ToTranslation, st);
        scale = LerpVector(track.FromScale, track.ToScale, st);
        opacity = Math.Clamp(track.FromOpacity + (track.ToOpacity - track.FromOpacity) * ot, 0.0, 1.0);
    }

    private static Vector3D LerpVector(Vector3D a, Vector3D b, double t) =>
        new(
            a.X + (b.X - a.X) * t,
            a.Y + (b.Y - a.Y) * t,
            a.Z + (b.Z - a.Z) * t);

    private static int ScaledDuration(int baseMs, double remainingFraction, double minFraction) =>
        Math.Max(45, (int)Math.Round(DurationFor(MotionCategory.DetailEffects, baseMs) * Math.Clamp(remainingFraction, minFraction, 1.0)));

    private static double Linear(double t) => t;

    private static void CancelPending(MotionTrack track)
    {
        var pending = track.CleanupPending;
        track.CleanupPending = null;
        pending?.Invoke();
    }

    private static int _activeAddsSincePrune;

    private static MotionTrack GetOrCreateTrack(Control control)
    {
        if (Tracks.TryGetValue(control, out var existing))
            return existing;

        if (++_activeAddsSincePrune >= 64)
        {
            _activeAddsSincePrune = 0;
            for (int i = ActiveControls.Count - 1; i >= 0; i--)
            {
                if (!ActiveControls[i].TryGetTarget(out _))
                    ActiveControls.RemoveAt(i);
            }
        }

        var created = new MotionTrack();
        Tracks.Add(control, created);
        ActiveControls.Add(new WeakReference<Control>(control));
        return created;
    }

    private static void CancelDisabledAnimations()
    {
        for (int i = ActiveControls.Count - 1; i >= 0; i--)
        {
            if (!ActiveControls[i].TryGetTarget(out var control))
            {
                ActiveControls.RemoveAt(i);
                continue;
            }

            if (!Tracks.TryGetValue(control, out var track))
                continue;

            if (IsCategoryEnabled(track.Category))
                continue;

            track.Generation++;
            track.OpacityGeneration++;
            track.ExpandGen++;
            track.ChevronGen++;
            track.TabSwitchGen++;
            CancelPending(track);

            if (track.IsExpandTrack)
            {
                SnapExpandState(control, track, track.HasInitializedOpen ? track.IsOpen : control.IsVisible);
            }
            else if (track.IsTabSwitchTrack)
            {
                SnapTabSwitchRest(control, track);
            }
            else if (track.ControlsVisibility && track.HasInitializedOpen)
            {
                control.IsVisible = track.IsOpen;
                if (track.SecondaryTarget != null || !track.IsOpen)
                    control.IsHitTestVisible = track.IsOpen;
            }

            if (track.IsChevronTrack)
            {
                EnsureChevronRotateTransform(control).Angle =
                    track.IsChevronExpanded ? GetChevronExpandedAngle(control) : 0.0;
            }

            if (!track.IsExpandTrack && !track.IsTabSwitchTrack)
                SnapToRest(control, track);
        }
    }
}
