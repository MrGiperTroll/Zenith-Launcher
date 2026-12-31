using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ZenithLauncher.UI.Animations;

public static partial class ZenithMotion
{
    private static void OnRevealOnAttachChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        control.AttachedToVisualTree -= OnRevealControlAttached;
        control.DetachedFromVisualTree -= OnRevealControlDetached;
        if (e.GetNewValue<bool>())
        {
            control.AttachedToVisualTree += OnRevealControlAttached;
            control.DetachedFromVisualTree += OnRevealControlDetached;
            if (control.IsAttachedToVisualTree() && control.IsEffectivelyVisible)
                OpenDropdown(control);
        }
        else
        {
            CloseDropdown(control);
        }
    }

    private static void OnRevealControlAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control control) OpenDropdown(control);
    }

    private static void OnRevealControlDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control control) CloseDropdown(control);
    }

    private static void OpenDropdown(Control control)
    {
        var track = GetOrCreateTrack(control);
        if (track.DropdownOpen) return;
        track.DropdownOpen = true;
        track.Category = MotionCategory.Dropdowns;
        CancelPending(track);
        uint generation = ++track.Generation;

        if (!IsCategoryEnabled(MotionCategory.Dropdowns))
        {
            SnapToRest(control, track);
            return;
        }

        // The popup window can be attached several frames before its first
        // composition commit. Seed the alpha now and integrate from the first
        // frame, rather than burning a complete 100ms animation while mounting.
        // Opening remains immediately interactive and changes no layout or scale.
        const double startOpacity = 0.35;
        const double startY = -4;
        control.Opacity = startOpacity;
        RunWhenReady(control, track, generation, needsBounds: false, (ctrl, comp) =>
        {
            if (track.Generation != generation || !track.DropdownOpen) return;
            if (!IsCategoryEnabled(MotionCategory.Dropdowns))
            {
                SnapToRest(ctrl, track);
                return;
            }

            var root = TopLevel.GetTopLevel(ctrl);
            if (root == null)
            {
                SnapToRest(ctrl, track);
                return;
            }

            int duration = DurationFor(MotionCategory.Dropdowns, 125);
            comp.StopAnimation("Translation");
            comp.StopAnimation("Scale");
            comp.StopAnimation("Opacity");
            comp.Scale = UnitScale;
            comp.Translation = new Vector3D(0, startY, 0);
            track.IsAnimating = true;
            track.IsOpacityAnimating = true;
            track.FromTranslation = new Vector3D(0, startY, 0);
            track.ToTranslation = ZeroTranslation;
            track.FromScale = track.ToScale = UnitScale;
            track.FromOpacity = startOpacity;
            track.ToOpacity = 1;
            track.DurationMs = track.OpacityDurationMs = duration;
            track.StartTicks = track.OpacityStartTicks = Stopwatch.GetTimestamp();
            track.SpatialCurve = track.OpacityCurve = EaseOut;
            var clock = new MotionFrameClock();
            clock.Start(track.StartTicks);
            double elapsed = 0;

            static double EaseOut(double t) => 1 - (1 - t) * (1 - t);

            void Step(TimeSpan _)
            {
                if (track.Generation != generation || !track.DropdownOpen) return;
                if (!IsCategoryEnabled(MotionCategory.Dropdowns) || !ctrl.IsEffectivelyVisible ||
                    TopLevel.GetTopLevel(ctrl) != root)
                {
                    SnapToRest(ctrl, track);
                    return;
                }

                elapsed += clock.Tick(Stopwatch.GetTimestamp()) * 1000;
                double t = Math.Clamp(elapsed / duration, 0, 1);
                if (t >= 1)
                {
                    SnapToRest(ctrl, track);
                    return;
                }

                double eased = EaseOut(t);
                comp.Translation = new Vector3D(0, startY * (1 - eased), 0);
                ctrl.Opacity = startOpacity + (1 - startOpacity) * eased;
                root.RequestAnimationFrame(Step);
            }

            root.RequestAnimationFrame(Step);
        });
    }

    private static void CloseDropdown(Control control)
    {
        if (!Tracks.TryGetValue(control, out var track) || !track.DropdownOpen) return;
        track.DropdownOpen = false;
        CancelControl(control);
    }

    private static void OnDropdownPopupMotionChanged(Popup popup, AvaloniaPropertyChangedEventArgs e)
    {
        popup.Opened -= OnDropdownPopupOpened;
        popup.Closed -= OnDropdownPopupClosed;
        if (e.GetNewValue<bool>())
        {
            popup.Opened += OnDropdownPopupOpened;
            popup.Closed += OnDropdownPopupClosed;
            if (popup.IsOpen && popup.Child is Control target) OpenDropdown(target);
        }
        else if (popup.Child is Control target)
        {
            CloseDropdown(target);
        }
    }

    private static void OnDropdownPopupOpened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: Control target }) OpenDropdown(target);
    }

    private static void OnDropdownPopupClosed(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: Control target }) CloseDropdown(target);
    }

    private static void OnSubmenuPopupMotionChanged(Popup popup, AvaloniaPropertyChangedEventArgs e)
    {
        popup.Opened -= OnSubmenuPopupOpened;
        popup.Closed -= OnSubmenuPopupClosed;

        if (e.GetNewValue<bool>())
        {
            ApplySubmenuPopupStyle(popup);
            popup.Opened += OnSubmenuPopupOpened;
            popup.Closed += OnSubmenuPopupClosed;
        }
    }

    private static void ApplySubmenuPopupStyle(Popup popup)
    {
        popup.SetCurrentValue(Popup.HorizontalOffsetProperty, 6.0);
        if (popup.Child is not Border border)
            return;

        border[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("CardAltBrush");
        border[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BorderStrongBrush");
        border[!TextBlock.FontFamilyProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppFontFamily");
        border.SetCurrentValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetCurrentValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetCurrentValue(Border.PaddingProperty, new Thickness(4));
        border.SetCurrentValue(Border.BoxShadowProperty, BoxShadows.Parse("0 10 28 0 #50000000"));

        if (border.Child is ScrollViewer scrollViewer)
        {
            scrollViewer.SetCurrentValue(ScrollViewer.BackgroundProperty, Brushes.Transparent);
            scrollViewer.SetCurrentValue(ScrollViewer.BorderThicknessProperty, new Thickness(0));
        }
    }

    private static void OnSubmenuPopupOpened(object? sender, EventArgs e)
    {
        if (sender is not Popup { Child: Control target } popup)
            return;

        ApplySubmenuPopupStyle(popup);

        OpenDropdown(target);
    }

    private static void OnSubmenuPopupClosed(object? sender, EventArgs e) =>
        OnDropdownPopupClosed(sender, e);

    /// <summary>
    /// Smoothly reveals or dismisses an inline side submenu panel (such as the sidebar account switcher)
    /// using the unified SubmenuPopupMotion envelope while respecting Interface Animations.
    /// </summary>
    public static void HandleSubmenuPanelOpenChanged(Control? panel, bool isVisible)
    {
        if (panel == null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => HandleSubmenuPanelOpenChanged(panel, isVisible));
            return;
        }

        var category = ResolveCategory(panel, MotionCategory.Dropdowns);
        var track = GetOrCreateTrack(panel);
        track.Category = category;
        track.ControlsVisibility = true;
        CancelPending(track);

        if (!track.HasInitializedOpen)
        {
            track.HasInitializedOpen = true;
            if (!isVisible)
            {
                track.Generation++;
                track.OpacityGeneration++;
                track.IsOpen = false;
                track.IsAnimating = false;
                track.IsOpacityAnimating = false;
                panel.IsVisible = false;
                panel.IsHitTestVisible = false;
                panel.Opacity = 1.0;
                return;
            }
        }

        uint gen = ++track.Generation;
        track.IsOpen = isVisible;

        if (!IsCategoryEnabled(category))
        {
            panel.IsVisible = isVisible;
            panel.IsHitTestVisible = isVisible;
            SnapToRest(panel, track);
            return;
        }

        if (isVisible)
        {
            panel.IsVisible = true;
            panel.IsHitTestVisible = true;
            AnimateEntrance(
                panel,
                startScale: 1,
                startOpacity: 0.25,
                durationMs: 100,
                category: category);
        }
        else
        {
            panel.IsHitTestVisible = false;

            var comp = panel.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(panel) : null;
            if (!panel.IsVisible || comp == null)
            {
                panel.IsVisible = false;
                SnapToRest(panel, track);
                return;
            }

            if (panel.Bounds.Width > 0 && panel.Bounds.Height > 0)
                comp.CenterPoint = new Vector3D(panel.Bounds.Width * 0.5, panel.Bounds.Height * 0.5, 0);

            Vector3D fromTrans;
            Vector3D fromScale;
            double fromOp;
            if (track.IsAnimating)
            {
                SampleCurrent(track, out fromTrans, out fromScale, out fromOp);
            }
            else
            {
                fromTrans = ZeroTranslation;
                fromScale = UnitScale;
                fromOp = 1.0;
            }

            int ms = ScaledDuration(75, fromOp, 0.3);
            StartCompositeMotion(
                panel,
                comp,
                track,
                gen,
                ms,
                ms,
                fromTrans,
                ZeroTranslation,
                fromScale,
                UnitScale,
                fromOp,
                0.0,
                ExitAccelerate,
                ExitAccelerate,
                animateScale: false,
                animateTranslation: Math.Abs(fromTrans.X) > 0.1 || Math.Abs(fromTrans.Y) > 0.1);

            _ = FinishExitAfterAsync(panel, track, null, null, gen, comp.Compositor, ms);
        }
    }

    /// <summary>
    /// Smoothly reveals or collapses an inline accordion/section container by animating bounded
    /// MaxHeight + Opacity + subtle vertical travel, then releasing MaxHeight to Infinity when open.
    /// </summary>
    public static void HandleExpandOpenChanged(Control? control, bool isExpanded)
    {
        if (control == null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => HandleExpandOpenChanged(control, isExpanded));
            return;
        }

        var track = GetOrCreateTrack(control);
        track.IsExpandTrack = true;
        track.Category = ResolveCategory(control, MotionCategory.DetailEffects);
        track.ControlsVisibility = true;

        bool wasInitialized = track.HasInitializedOpen;
        if (!wasInitialized)
        {
            track.HasInitializedOpen = true;
            if (!isExpanded && (!control.IsAttachedToVisualTree() || control.Bounds.Height <= 0))
            {
                SnapExpandState(control, track, isOpen: false);
                return;
            }
            if (isExpanded && !control.IsAttachedToVisualTree())
            {
                SnapExpandState(control, track, isOpen: true);
                return;
            }
            track.IsOpen = !isExpanded;
        }
        else if (track.IsOpen == isExpanded)
        {
            return;
        }

        track.IsOpen = isExpanded;
        uint expandGen = ++track.ExpandGen;
        CancelPending(track);

        if (!IsCategoryEnabled(track.Category))
        {
            SnapExpandState(control, track, isExpanded);
            return;
        }

        if (isExpanded)
        {
            StartExpandAnimation(control, track, expandGen);
        }
        else
        {
            StartCollapseAnimation(control, track, expandGen);
        }
    }

    private static void StartExpandAnimation(Control control, MotionTrack track, uint expandGen)
    {
        double fromH = track.IsExpandAnimating && double.IsFinite(track.CurrentExpandHeight)
            ? Math.Max(0.0, track.CurrentExpandHeight)
            : 0.0;
        double fromOp = track.IsExpandAnimating ? Math.Clamp(control.Opacity, 0.0, 1.0) : 0.0;

        control.IsVisible = true;
        control.IsHitTestVisible = true;
        control.ClipToBounds = true;

        double targetH = Math.Max(fromH, MeasureExpandedHeight(control));
        if (targetH <= 0.5)
        {
            control.MaxHeight = fromH;
            control.Opacity = fromOp;
            Dispatcher.UIThread.Post(() =>
            {
                if (track.ExpandGen != expandGen || !track.IsOpen)
                    return;

                double deferredH = MeasureExpandedHeight(control);
                if (deferredH <= 0.5 || !IsCategoryEnabled(track.Category))
                {
                    SnapExpandState(control, track, isOpen: true);
                    return;
                }

                RunExpandFrameLoop(control, track, expandGen, fromH, deferredH, fromOp, toOpen: true, durationMs: 120);
            }, DispatcherPriority.Loaded);
            return;
        }

        RunExpandFrameLoop(control, track, expandGen, fromH, targetH, fromOp, toOpen: true, durationMs: 120);
    }

    private static void StartCollapseAnimation(Control control, MotionTrack track, uint expandGen)
    {
        double fromH = double.IsFinite(track.CurrentExpandHeight) && track.IsExpandAnimating
            ? track.CurrentExpandHeight
            : (control.Bounds.Height > 0 ? control.Bounds.Height : MeasureExpandedHeight(control));

        if (!control.IsVisible || fromH <= 0.5)
        {
            SnapExpandState(control, track, isOpen: false);
            return;
        }

        double fromOp = Math.Clamp(control.Opacity, 0.0, 1.0);
        control.IsHitTestVisible = false;
        control.ClipToBounds = true;
        RunExpandFrameLoop(control, track, expandGen, fromH, 0.0, fromOp, toOpen: false, durationMs: 100);
    }

    private static void RunExpandFrameLoop(
        Control control,
        MotionTrack track,
        uint expandGen,
        double fromH,
        double toH,
        double fromOp,
        bool toOpen,
        int durationMs)
    {
        var topLevel = TopLevel.GetTopLevel(control);
        if (topLevel == null || !IsCategoryEnabled(track.Category))
        {
            SnapExpandState(control, track, toOpen);
            return;
        }

        track.IsExpandAnimating = true;
        track.CurrentExpandHeight = fromH;
        control.MaxHeight = Math.Max(0.0, fromH);
        control.Opacity = fromOp;

        var comp = control.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(control) : null;
        double startOffsetY = comp?.Translation.Y ?? 0;
        double endOffsetY = 0.0;
        if (comp != null)
            comp.Translation = startOffsetY != 0.0 ? new Vector3D(0, startOffsetY, 0) : ZeroTranslation;

        long startTicks = Stopwatch.GetTimestamp();
        MotionCategory capturedCategory = track.Category;
        int scaledMs = DurationFor(capturedCategory, durationMs);

        void Step(TimeSpan _)
        {
            if (track.ExpandGen != expandGen || track.IsOpen != toOpen)
                return;

            if (!IsCategoryEnabled(capturedCategory))
            {
                SnapExpandState(control, track, toOpen);
                return;
            }

            var tl = TopLevel.GetTopLevel(control);
            if (tl == null)
            {
                SnapExpandState(control, track, toOpen);
                return;
            }

            double elapsedMs = Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;
            double rawT = Math.Clamp(elapsedMs / scaledMs, 0.0, 1.0);
            if (rawT >= 1.0)
            {
                SnapExpandState(control, track, toOpen);
                return;
            }

            double eased = (toOpen ? FluidEnter : SpatialGlide).Ease(rawT);
            double h = Math.Max(0.0, fromH + (toH - fromH) * eased);
            track.CurrentExpandHeight = h;
            control.MaxHeight = h;

            double op = toOpen
                ? fromOp + (1.0 - fromOp) * SilkFade.Ease(rawT)
                : fromOp * Math.Clamp(1.0 - rawT * 1.18, 0.0, 1.0);
            control.Opacity = Math.Clamp(op, 0.0, 1.0);

            var currentComp = control.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(control) : null;
            if (currentComp != null)
            {
                double offsetY = startOffsetY + (endOffsetY - startOffsetY) * eased;
                currentComp.Translation = new Vector3D(0, offsetY, 0);
            }

            tl.RequestAnimationFrame(Step);
        }

        topLevel.RequestAnimationFrame(Step);
    }

    private static void SnapExpandState(Control control, MotionTrack track, bool isOpen)
    {
        track.IsExpandTrack = true;
        track.IsOpen = isOpen;
        track.IsExpandAnimating = false;
        track.CurrentExpandHeight = double.NaN;

        control.IsVisible = isOpen;
        control.IsHitTestVisible = isOpen;
        control.MaxHeight = double.PositiveInfinity;
        control.ClipToBounds = false;
        control.Opacity = 1.0;

        var comp = control.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(control) : null;
        if (comp != null)
        {
            comp.StopAnimation("Translation");
            comp.Translation = ZeroTranslation;
        }
    }

    private static double ResolveMeasureWidth(Control control)
    {
        if (control.Bounds.Width > 0)
            return control.Bounds.Width;

        Visual? cursor = control.GetVisualParent();
        while (cursor != null)
        {
            if (cursor.Bounds.Width > 0)
            {
                double width = cursor.Bounds.Width;
                if (cursor is Decorator dec)
                    width -= dec.Padding.Left + dec.Padding.Right;
                else if (cursor is TemplatedControl tc)
                    width -= tc.Padding.Left + tc.Padding.Right;

                width -= control.Margin.Left + control.Margin.Right;
                return Math.Max(1.0, width);
            }

            cursor = cursor.GetVisualParent();
        }

        return double.PositiveInfinity;
    }

    private static double MeasureExpandedHeight(Control control)
    {
        double prevMaxH = control.MaxHeight;
        double prevH = control.Height;
        bool prevVisible = control.IsVisible;
        control.IsVisible = true;
        control.Height = double.NaN;
        control.MaxHeight = double.PositiveInfinity;
        control.Measure(new Size(ResolveMeasureWidth(control), double.PositiveInfinity));
        double height = control.DesiredSize.Height;
        control.Height = prevH;
        control.MaxHeight = prevMaxH;
        control.IsVisible = prevVisible;
        return height;
    }

    /// <summary>
    /// Rotates a section chevron smoothly between collapsed (0 deg) and expanded angles
    /// (default 180 deg, or 90 deg for right-pointing chevrons via ChevronExpandedAngle).
    /// </summary>
    public static void HandleChevronExpandedChanged(Control? chevron, bool isExpanded)
    {
        if (chevron == null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => HandleChevronExpandedChanged(chevron, isExpanded));
            return;
        }

        var track = GetOrCreateTrack(chevron);
        track.IsChevronTrack = true;
        track.Category = ResolveCategory(chevron, MotionCategory.DetailEffects);
        track.IsChevronExpanded = isExpanded;

        double targetAngle = isExpanded ? GetChevronExpandedAngle(chevron) : 0.0;
        var rotate = EnsureChevronRotateTransform(chevron);

        bool firstInit = !track.HasInitializedChevron;
        track.HasInitializedChevron = true;

        uint chevronGen = ++track.ChevronGen;
        if ((firstInit && !chevron.IsAttachedToVisualTree()) || !IsCategoryEnabled(track.Category))
        {
            rotate.Angle = targetAngle;
            return;
        }

        AnimateChevronAngle(chevron, track, chevronGen, rotate, targetAngle, durationMs: 175);
    }

    private static void RefreshChevronTargetAngle(Control? chevron)
    {
        if (chevron == null) return;
        if (!Tracks.TryGetValue(chevron, out var track) || !track.IsChevronTrack || !track.IsChevronExpanded)
            return;

        track.ChevronGen++;
        EnsureChevronRotateTransform(chevron).Angle = GetChevronExpandedAngle(chevron);
    }

    private static RotateTransform EnsureChevronRotateTransform(Control chevron)
    {
        chevron.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        if (chevron.RenderTransform is RotateTransform existing)
            return existing;

        var created = new RotateTransform(0.0);
        chevron.RenderTransform = created;
        return created;
    }

    private static void AnimateChevronAngle(
        Control chevron,
        MotionTrack track,
        uint chevronGen,
        RotateTransform rotate,
        double targetAngle,
        int durationMs)
    {
        double startAngle = rotate.Angle;
        if (Math.Abs(targetAngle - startAngle) < 0.1)
        {
            rotate.Angle = targetAngle;
            return;
        }

        var topLevel = TopLevel.GetTopLevel(chevron);
        if (topLevel == null)
        {
            rotate.Angle = targetAngle;
            return;
        }

        long startTicks = Stopwatch.GetTimestamp();
        MotionCategory capturedCategory = track.Category;
        int scaledMs = DurationFor(capturedCategory, durationMs);

        void Step(TimeSpan _)
        {
            if (track.ChevronGen != chevronGen)
                return;

            if (!IsCategoryEnabled(capturedCategory))
            {
                rotate.Angle = track.IsChevronExpanded ? GetChevronExpandedAngle(chevron) : 0.0;
                return;
            }

            var tl = TopLevel.GetTopLevel(chevron);
            if (tl == null)
            {
                rotate.Angle = targetAngle;
                return;
            }

            double elapsedMs = Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;
            double rawT = Math.Clamp(elapsedMs / scaledMs, 0.0, 1.0);
            if (rawT >= 1.0)
            {
                rotate.Angle = targetAngle;
                return;
            }

            double eased = FluidEnter.Ease(rawT);
            rotate.Angle = startAngle + (targetAngle - startAngle) * eased;
            tl.RequestAnimationFrame(Step);
        }

        topLevel.RequestAnimationFrame(Step);
    }
}
