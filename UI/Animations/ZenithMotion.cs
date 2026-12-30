using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ZenithLauncher.UI.Animations;

public static partial class ZenithMotion
{
    /// <summary>
    /// Registers top-level window lifecycle and ensures hover transition resources reflect the toggle state.
    /// </summary>
    public static void RegisterWindow(Window window)
    {
        if (window == null) return;
        ApplyHoverTransitionResources(_isEnabled);
    }

    /// <summary>
    /// Updates O(1) application resources so Styles toggle hover BrushTransitions without tree-wide selectors.
    /// </summary>
    public static void ApplyHoverTransitionResources(bool enabled, Application? app = null)
    {
        app ??= Application.Current;
        if (app == null) return;

        app.Resources[MotionCtrlBgTransitionsKey] = enabled ? EnabledCtrlBgTransitions : EmptyTransitions;
        app.Resources[MotionCtrlBgFgTransitionsKey] = enabled ? EnabledCtrlBgFgTransitions : EmptyTransitions;
        app.Resources[MotionCtrlBgBorderTransitionsKey] = enabled ? EnabledCtrlBgBorderTransitions : EmptyTransitions;
        app.Resources[MotionBorderBgTransitionsKey] = enabled ? EnabledBorderBgTransitions : EmptyTransitions;
        app.Resources[MotionBorderBgBorderTransitionsKey] = enabled ? EnabledBorderBgBorderTransitions : EmptyTransitions;
        app.Resources[MotionPresenterBgTransitionsKey] = enabled ? EnabledPresenterBgTransitions : EmptyTransitions;
    }

    public static void SetEnabled(bool enabled)
    {
        Configure(
            enabled,
            _pageTransitionsEnabled,
            _tabTransitionsEnabled,
            _modalsEnabled,
            _sidebarsEnabled,
            _popupsEnabled,
            _smoothScrollEnabled,
            _startupEnabled);
    }

    /// <summary>
    /// Applies master UI animation toggle, per-category toggles, and independent smooth scroll setting immediately.
    /// </summary>
    public static void Configure(
        bool masterEnabled,
        bool pageTransitions,
        bool tabTransitions,
        bool modals,
        bool sidebars,
        bool popups,
        bool smoothScroll,
        bool startup = true)
    {
        void Apply()
        {
            bool masterChanged = _isEnabled != masterEnabled;
            bool scrollChanged = _smoothScrollEnabled != smoothScroll;
            bool anyMotionChanged = masterChanged
                || _pageTransitionsEnabled != pageTransitions
                || _tabTransitionsEnabled != tabTransitions
                || _modalsEnabled != modals
                || _sidebarsEnabled != sidebars
                || _popupsEnabled != popups
                || _startupEnabled != startup;

            _isEnabled = masterEnabled;
            _pageTransitionsEnabled = pageTransitions;
            _tabTransitionsEnabled = tabTransitions;
            _modalsEnabled = modals;
            _sidebarsEnabled = sidebars;
            _popupsEnabled = popups;
            _smoothScrollEnabled = smoothScroll;
            _startupEnabled = startup;

            ApplyHoverTransitionResources(masterEnabled);
            CancelDisabledAnimations();

            if (masterChanged)
                EnabledChanged?.Invoke(masterEnabled);

            if (anyMotionChanged)
                MotionConfigChanged?.Invoke();

            if (scrollChanged)
                SmoothScrollEnabledChanged?.Invoke(smoothScroll);
        }

        if (Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Dispatcher.UIThread.Post(Apply);
    }

    /// <summary>
    /// Synchronizes initial visibility and initialized state for a panel controlled by AnimateSlidePanel
    /// without running an entrance/exit transition.
    /// </summary>
    public static void SyncVisibilityImmediate(Control? control, bool isVisible)
    {
        if (control == null) return;
        var track = GetOrCreateTrack(control);
        track.Category = MotionCategory.Sidebars;
        track.ControlsVisibility = true;
        track.HasInitializedOpen = true;
        track.IsOpen = isVisible;
        track.Generation++;
        track.OpacityGeneration++;
        CancelPending(track);
        control.IsVisible = isVisible;
        control.IsHitTestVisible = isVisible;
        SnapToRest(control, track);
    }

    /// <summary>
    /// Cancels any active animation on a control (for example, when its host page hides) and restores neutral visual state.
    /// </summary>
    public static void CancelControl(Control? control)
    {
        if (control == null) return;
        if (!Tracks.TryGetValue(control, out var track)) return;

        track.Generation++;
        track.OpacityGeneration++;
        CancelPending(track);
        SnapToRest(control, track);
    }

    /// <summary>
    /// Animates a newly opened/navigated view into place using render-thread Scale/Translation
    /// around true centered bounds paired with synchronized VSync Opacity dissolve.
    /// </summary>
    public static void AnimateEntrance(
        Control? control,
        double offsetX = 0,
        double offsetY = 0,
        double startScale = 0.96,
        double startOpacity = 0.0,
        int durationMs = 280,
        MotionCategory category = MotionCategory.PageAndCatalog)
    {
        if (control == null || control is Window) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => AnimateEntrance(control, offsetX, offsetY, startScale, startOpacity, durationMs, category));
            return;
        }

        var track = GetOrCreateTrack(control);
        var resolvedCategory = ResolveCategory(control, category);
        track.Category = resolvedCategory;
        CancelPending(track);
        uint gen = ++track.Generation;

        if (!IsCategoryEnabled(resolvedCategory) || durationMs <= 0)
        {
            SnapToRest(control, track);
            return;
        }

        bool needsScale = Math.Abs(startScale - 1.0) > 0.001;
        RunWhenReady(control, track, gen, needsBounds: needsScale, (ctrl, comp) =>
        {
            if (!IsCategoryEnabled(resolvedCategory) || track.Generation != gen)
            {
                if (!IsCategoryEnabled(resolvedCategory)) SnapToRest(ctrl, track);
                return;
            }

            Vector3D fromTrans;
            Vector3D fromScale;
            double fromOp;
            if (track.IsAnimating)
            {
                SampleCurrent(track, out fromTrans, out fromScale, out fromOp);
            }
            else
            {
                fromTrans = new Vector3D(offsetX, offsetY, 0);
                fromScale = new Vector3D(startScale, startScale, 1.0);
                fromOp = Math.Clamp(startOpacity, 0.0, 1.0);
            }

            if (ctrl.Bounds.Width > 0 && ctrl.Bounds.Height > 0)
                comp.CenterPoint = new Vector3D(ctrl.Bounds.Width * 0.5, ctrl.Bounds.Height * 0.5, 0);

            bool hasSlide = Math.Abs(offsetX) >= 16.0 || Math.Abs(offsetY) >= 16.0;
            bool isTabCategory = resolvedCategory == MotionCategory.InternalTabs;
            Easing spatialEasing = isTabCategory
                ? SoftTabCurve
                : (hasSlide ? SpatialGlide : FluidEnter);
            Easing opacityEasing = isTabCategory ? SoftTabFade : SilkFade;
            double opRatio = isTabCategory ? 0.90 : 0.88;
            int opacityMs = Math.Clamp((int)Math.Round(durationMs * opRatio), 160, 275);

            StartCompositeMotion(
                ctrl,
                comp,
                track,
                gen,
                durationMs,
                opacityMs,
                fromTrans,
                ZeroTranslation,
                fromScale,
                UnitScale,
                fromOp,
                1.0,
                spatialEasing,
                opacityEasing,
                animateScale: needsScale || Math.Abs(fromScale.X - 1.0) > 0.001,
                animateTranslation: hasSlide || Math.Abs(offsetX) > 0.1 || Math.Abs(offsetY) > 0.1 || Math.Abs(fromTrans.X) > 0.1 || Math.Abs(fromTrans.Y) > 0.1);
        });
    }

    /// <summary>
    /// Expressive directional horizontal swipe for catalog category pills (Modpacks | Mods | Resource Packs | Data Packs | Shader Packs | Worlds).
    /// Positive directionSign slides in from the right; negative slides in from the left.
    /// </summary>
    public static void AnimateCatalogSwipe(Control? control, int directionSign, int durationMs = 310)
    {
        double offsetX = directionSign >= 0 ? 96.0 : -96.0;
        AnimateEntrance(
            control,
            offsetX: offsetX,
            offsetY: 0,
            startScale: 0.986,
            startOpacity: 0.0,
            durationMs: durationMs,
            category: MotionCategory.PageAndCatalog);
    }

    /// <summary>
    /// Gentle pure-opacity reveal (zero spatial translation) when real catalog cards replace skeleton placeholders.
    /// </summary>
    public static void AnimateOpacityReveal(Control? control, int durationMs = 200)
    {
        AnimateEntrance(
            control,
            offsetX: 0,
            offsetY: 0,
            startScale: 1.0,
            startOpacity: 0.0,
            durationMs: durationMs,
            category: MotionCategory.PageAndCatalog);
    }

    /// <summary>
    /// Soft, unhurried directional slide for internal section tabs (Settings, Instance Edit, Project Details, Import Modal).
    /// </summary>
    public static void AnimateDirectionalTab(
        Control? control,
        int directionSign,
        double distance = 44.0,
        int durationMs = 280)
    {
        double offsetX = directionSign == 0 ? 0.0 : (directionSign > 0 ? distance : -distance);
        AnimateEntrance(
            control,
            offsetX: offsetX,
            offsetY: 0,
            startScale: directionSign == 0 ? 0.976 : 0.986,
            startOpacity: 0.0,
            durationMs: durationMs,
            category: MotionCategory.InternalTabs);
    }

    /// <summary>
    /// Soft centered depth-scale + cross-dissolve fallback for internal tabs.
    /// </summary>
    public static void TransitionTab(
        Control? control,
        double offsetX = 0,
        double offsetY = 0,
        double startOpacity = 0.0,
        int durationMs = 275)
    {
        AnimateEntrance(
            control,
            offsetX,
            offsetY,
            startScale: 0.976,
            startOpacity: startOpacity,
            durationMs: durationMs,
            category: MotionCategory.InternalTabs);
    }

    /// <summary>
    /// Smoothly interpolates container height and fades inner tab content when switching tabs
    /// (e.g. plugin card Settings | Permissions | Audit) without vertical layout jumps.
    /// </summary>
    public static void HandleTabSwitchKeyChanged(Control? container, string? newKey)
    {
        if (container == null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => HandleTabSwitchKeyChanged(container, newKey));
            return;
        }

        var track = GetOrCreateTrack(container);
        track.IsTabSwitchTrack = true;
        track.Category = ResolveCategory(container, MotionCategory.InternalTabs);

        if (!track.HasInitializedTabSwitch)
        {
            track.HasInitializedTabSwitch = true;
            track.LastTabSwitchKey = newKey;
            return;
        }

        if (string.Equals(track.LastTabSwitchKey, newKey, StringComparison.Ordinal))
            return;

        track.LastTabSwitchKey = newKey;
        uint tabGen = ++track.TabSwitchGen;

        if (!container.IsVisible || !container.IsAttachedToVisualTree() || !IsCategoryEnabled(track.Category))
        {
            SnapTabSwitchRest(container, track);
            return;
        }

        var topLevel = TopLevel.GetTopLevel(container);
        double fromH = container.Bounds.Height;
        if (topLevel == null || fromH <= 0.5)
        {
            SnapTabSwitchRest(container, track);
            return;
        }

        double targetH = MeasureExpandedHeight(container);
        if (targetH <= 0.5)
        {
            SnapTabSwitchRest(container, track);
            return;
        }

        track.IsTabSwitchAnimating = true;
        container.ClipToBounds = true;
        container.Height = fromH;
        container.Opacity = 0.0;

        var comp = container.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(container) : null;
        if (comp != null)
            comp.Translation = new Vector3D(0, 4.0, 0);

        const int durationMs = 170;
        long startTicks = Stopwatch.GetTimestamp();
        MotionCategory capturedCategory = track.Category;

        void Step(TimeSpan _)
        {
            if (track.TabSwitchGen != tabGen)
                return;

            if (!IsCategoryEnabled(capturedCategory))
            {
                SnapTabSwitchRest(container, track);
                return;
            }

            var tl = TopLevel.GetTopLevel(container);
            if (tl == null)
            {
                SnapTabSwitchRest(container, track);
                return;
            }

            double elapsedMs = Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;
            double rawT = Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);
            if (rawT >= 1.0)
            {
                SnapTabSwitchRest(container, track);
                return;
            }

            double eased = FluidEnter.Ease(rawT);
            container.Height = Math.Max(0.0, fromH + (targetH - fromH) * eased);
            container.Opacity = Math.Clamp(SilkFade.Ease(rawT), 0.0, 1.0);

            var currentComp = container.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(container) : null;
            if (currentComp != null)
                currentComp.Translation = new Vector3D(0, 4.0 * (1.0 - eased), 0);

            tl.RequestAnimationFrame(Step);
        }

        topLevel.RequestAnimationFrame(Step);
    }

    private static void SnapTabSwitchRest(Control container, MotionTrack track)
    {
        track.IsTabSwitchAnimating = false;
        container.Height = double.NaN;
        container.ClipToBounds = false;
        container.Opacity = 1.0;

        var comp = container.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(container) : null;
        if (comp != null)
        {
            comp.StopAnimation("Translation");
            comp.Translation = ZeroTranslation;
        }
    }
}
