using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ZenithLauncher.Models;

namespace ZenithLauncher.UI.Animations;

public static partial class ZenithMotion
{
    /// <summary>
    /// Registers top-level window lifecycle and ensures hover transition resources reflect the toggle state.
    /// </summary>
    public static void RegisterWindow(Window window)
    {
        if (window == null) return;
        // Respect the OS accessibility setting at startup and whenever the launcher
        // regains focus after the user changes it in Windows Settings.
        SetSystemMotionAllowed(StartupMark.AllowsSystemMotion());
        window.Activated += (_, _) => SetSystemMotionAllowed(StartupMark.AllowsSystemMotion());
        ApplyHoverTransitionResources(IsEnabled);
    }

    /// <summary>Controls only animated transitions; hover and focus states remain visible.</summary>
    public static void ApplyHoverTransitionResources(bool enabled, Application? app = null)
    {
        app ??= Application.Current;
        if (app == null) return;
        enabled &= IsCategoryEnabled(MotionCategory.DetailEffects);
        int ms = DurationFor(MotionCategory.DetailEffects, 150);
        app.Resources[MotionCtrlBgTransitionsKey] = enabled ? CreateCtrlBgTransitions(ms) : EmptyTransitions;
        app.Resources[MotionCtrlBgFgTransitionsKey] = enabled ? CreateCtrlBgFgTransitions(ms) : EmptyTransitions;
        app.Resources[MotionCtrlBgBorderTransitionsKey] = enabled ? CreateCtrlBgBorderTransitions(ms) : EmptyTransitions;
        app.Resources[MotionBorderBgTransitionsKey] = enabled ? CreateBorderBgTransitions(ms) : EmptyTransitions;
        app.Resources[MotionBorderBgBorderTransitionsKey] = enabled ? CreateBorderBgBorderTransitions(ms) : EmptyTransitions;
        app.Resources[MotionPresenterBgTransitionsKey] = enabled ? CreatePresenterBgTransitions(ms) : EmptyTransitions;
        app.Resources[MotionScrollbarTransitionsKey] = enabled
            ? new Transitions { new DoubleTransition
                {
                    Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(DurationFor(MotionCategory.DetailEffects, 90)),
                    Easing = new QuadraticEaseOut()
                } }
            : EmptyTransitions;
    }

    public static void SetEnabled(bool enabled) => Configure(
        enabled, _pageTransitionsEnabled, _tabTransitionsEnabled, _modalsEnabled,
        _sidebarsEnabled, _popupsEnabled, _smoothScrollEnabled, _startupEnabled,
        _catalogEnabled, _detailEffectsEnabled, _tuning, _dropdownsEnabled);

    public static void Configure(
        bool masterEnabled,
        bool pageTransitions,
        bool tabTransitions,
        bool modals,
        bool sidebars,
        bool popups,
        bool smoothScroll,
        bool startup = true,
        bool? catalog = null,
        bool? detailEffects = null,
        MotionTuning? tuning = null,
        bool? dropdowns = null)
    {
        void Apply()
        {
            var nextTuning = MotionTuning.Normalize(tuning);
            bool oldMaster = IsEnabled, oldScroll = IsSmoothScrollEnabled;
            bool nextCatalog = catalog ?? pageTransitions;
            bool nextDetail = detailEffects ?? tabTransitions;
            bool nextDropdowns = dropdowns ?? popups;
            bool gatesChanged = _isEnabled != masterEnabled
                || _pageTransitionsEnabled != pageTransitions
                || _tabTransitionsEnabled != tabTransitions
                || _modalsEnabled != modals
                || _sidebarsEnabled != sidebars
                || _popupsEnabled != popups
                || _dropdownsEnabled != nextDropdowns
                || _startupEnabled != startup
                || _catalogEnabled != nextCatalog
                || _detailEffectsEnabled != nextDetail;
            bool hoverChanged = _isEnabled != masterEnabled || _detailEffectsEnabled != nextDetail
                || _tuning.FeedbackSpeed != nextTuning.FeedbackSpeed;
            bool tuningChanged = _tuning != nextTuning;

            _isEnabled = masterEnabled;
            _pageTransitionsEnabled = pageTransitions;
            _tabTransitionsEnabled = tabTransitions;
            _modalsEnabled = modals;
            _sidebarsEnabled = sidebars;
            _popupsEnabled = popups;
            _dropdownsEnabled = nextDropdowns;
            _startupEnabled = startup;
            _smoothScrollEnabled = smoothScroll;
            _catalogEnabled = nextCatalog;
            _detailEffectsEnabled = nextDetail;
            _tuning = nextTuning;

            if (hoverChanged) ApplyHoverTransitionResources(IsEnabled);
            if (gatesChanged) CancelDisabledAnimations();
            if (oldMaster != IsEnabled) EnabledChanged?.Invoke(IsEnabled);
            if (gatesChanged || tuningChanged) MotionConfigChanged?.Invoke();
            if (oldScroll != IsSmoothScrollEnabled) SmoothScrollEnabledChanged?.Invoke(IsSmoothScrollEnabled);
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    internal static void SetSystemMotionAllowed(bool allowed)
    {
        if (_systemMotionAllowed == allowed) return;
        bool oldMaster = IsEnabled, oldScroll = IsSmoothScrollEnabled;
        _systemMotionAllowed = allowed;
        ApplyHoverTransitionResources(IsEnabled);
        CancelDisabledAnimations();
        if (oldMaster != IsEnabled) EnabledChanged?.Invoke(IsEnabled);
        MotionConfigChanged?.Invoke();
        if (oldScroll != IsSmoothScrollEnabled) SmoothScrollEnabledChanged?.Invoke(IsSmoothScrollEnabled);
    }

    public static double SpeedFactor(MotionCategory category) => category switch
    {
        MotionCategory.Catalog => _tuning.CatalogSpeed / 100.0,
        MotionCategory.PageAndCatalog or MotionCategory.InternalTabs => _tuning.NavigationSpeed / 100.0,
        MotionCategory.Startup => 1,
        _ => _tuning.FeedbackSpeed / 100.0
    };

    internal static double InertiaFactor(MotionCategory category) =>
        (category == MotionCategory.Catalog ? _tuning.CatalogInertia : _tuning.NavigationInertia) / 100.0;

    internal static double ScrollSpeedFactor => _tuning.ScrollSpeed / 100.0;

    public static int DurationFor(MotionCategory category, int milliseconds) =>
        Math.Max(1, (int)Math.Round(milliseconds / SpeedFactor(category)));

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
            int scaledMs = DurationFor(resolvedCategory, durationMs);
            int opacityMs = Math.Max(16, (int)Math.Round(scaledMs * opRatio));

            StartCompositeMotion(
                ctrl,
                comp,
                track,
                gen,
                scaledMs,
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
            category: MotionCategory.DetailEffects);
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
        track.Category = ResolveCategory(container, MotionCategory.DetailEffects);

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

        int durationMs = DurationFor(track.Category, 130);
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
