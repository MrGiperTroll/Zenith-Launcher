using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ZenithLauncher.UI.Animations;

public static partial class ZenithMotion
{
    /// <summary>
    /// Interruptible modal open/close animation coordinating backdrop dissolve and spring sheet card reveal.
    /// </summary>
    public static void HandleModalOpenChanged(Control? overlay, bool isOpen)
    {
        if (overlay == null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => HandleModalOpenChanged(overlay, isOpen));
            return;
        }

        var category = ResolveCategory(overlay, MotionCategory.Modals);
        var track = GetOrCreateTrack(overlay);
        track.Category = category;
        track.ControlsVisibility = true;
        CancelPending(track);

        var card = ResolveModalCard(overlay);
        track.SecondaryTarget = card;

        if (!track.HasInitializedOpen)
        {
            track.HasInitializedOpen = true;
            if (!isOpen)
            {
                track.Generation++;
                track.OpacityGeneration++;
                track.IsOpen = false;
                track.IsAnimating = false;
                track.IsOpacityAnimating = false;
                overlay.IsVisible = false;
                overlay.IsHitTestVisible = false;
                overlay.Opacity = 1.0;
                if (card != null) card.Opacity = 1.0;
                return;
            }
        }

        if (track.HasInitializedOpen && track.IsOpen == isOpen && isOpen == overlay.IsVisible && !track.IsAnimating)
        {
            return;
        }

        uint gen = ++track.Generation;
        track.IsOpen = isOpen;

        var cardTrack = card != null ? GetOrCreateTrack(card) : null;
        uint cardGen = 0;
        if (cardTrack != null)
        {
            cardTrack.Category = category;
            CancelPending(cardTrack);
            cardGen = ++cardTrack.Generation;
            cardTrack.IsOpen = isOpen;
        }

        if (!IsCategoryEnabled(category))
        {
            overlay.IsVisible = isOpen;
            overlay.IsHitTestVisible = isOpen;
            SnapToRest(overlay, track);
            if (card != null && cardTrack != null) SnapToRest(card, cardTrack);
            return;
        }

        if (isOpen)
        {
            overlay.IsVisible = true;
            overlay.IsHitTestVisible = true;

            Control layoutWaitTarget = card ?? overlay;
            RunWhenReady(layoutWaitTarget, track, gen, needsBounds: card != null, (targetCtrl, unusedComp) =>
            {
                if (!IsCategoryEnabled(category) || track.Generation != gen || !track.IsOpen)
                {
                    if (!IsCategoryEnabled(category))
                    {
                        overlay.IsVisible = track.IsOpen;
                        overlay.IsHitTestVisible = track.IsOpen;
                        SnapToRest(overlay, track);
                        if (card != null && cardTrack != null) SnapToRest(card, cardTrack);
                    }
                    return;
                }

                var ovComp = ElementComposition.GetElementVisual(overlay);
                if (ovComp == null)
                {
                    SnapToRest(overlay, track);
                    if (card != null && cardTrack != null) SnapToRest(card, cardTrack);
                    return;
                }

                SampleCurrent(track, out _, out _, out double ovFromOp);
                if (!track.IsAnimating) ovFromOp = 0.0;
                int ovMs = ScaledDuration(240, 1.0 - ovFromOp, 0.25);

                StartCompositeMotion(
                    overlay,
                    ovComp,
                    track,
                    gen,
                    ovMs,
                    ovMs,
                    ZeroTranslation,
                    ZeroTranslation,
                    UnitScale,
                    UnitScale,
                    ovFromOp,
                    1.0,
                    FluidEnter,
                    SilkFade,
                    animateScale: false,
                    animateTranslation: false);

                if (card != null && cardTrack != null)
                {
                    var cardComp = ElementComposition.GetElementVisual(card);
                    if (cardComp != null)
                    {
                        if (card.Bounds.Width > 0 && card.Bounds.Height > 0)
                            cardComp.CenterPoint = new Vector3D(card.Bounds.Width * 0.5, card.Bounds.Height * 0.5, 0);

                        Vector3D fromTrans;
                        Vector3D fromScale;
                        double cardFromOp;
                        if (cardTrack.IsAnimating)
                        {
                            SampleCurrent(cardTrack, out fromTrans, out fromScale, out cardFromOp);
                        }
                        else
                        {
                            fromTrans = new Vector3D(0, 24, 0);
                            fromScale = new Vector3D(0.905, 0.905, 1.0);
                            cardFromOp = 0.0;
                        }

                        int cardMs = ScaledDuration(315, 1.0 - cardFromOp, 0.25);
                        int cardOpMs = Math.Clamp((int)Math.Round(cardMs * 0.72), 140, 230);
                        StartCompositeMotion(
                            card,
                            cardComp,
                            cardTrack,
                            cardGen,
                            cardMs,
                            cardOpMs,
                            fromTrans,
                            ZeroTranslation,
                            fromScale,
                            UnitScale,
                            cardFromOp,
                            1.0,
                            SheetSpring,
                            SilkFade,
                            animateScale: true,
                            animateTranslation: true);
                    }
                }
            });
        }
        else
        {
            overlay.IsHitTestVisible = false;

            var ovComp = overlay.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(overlay) : null;
            if (!overlay.IsVisible || ovComp == null)
            {
                overlay.IsVisible = false;
                SnapToRest(overlay, track);
                if (card != null && cardTrack != null) SnapToRest(card, cardTrack);
                return;
            }

            SampleCurrent(track, out _, out _, out double ovFromOp);
            if (!track.IsAnimating) ovFromOp = 1.0;
            int exitMs = ScaledDuration(185, ovFromOp, 0.3);

            StartCompositeMotion(
                overlay,
                ovComp,
                track,
                gen,
                exitMs,
                exitMs,
                ZeroTranslation,
                ZeroTranslation,
                UnitScale,
                UnitScale,
                ovFromOp,
                0.0,
                ExitAccelerate,
                ExitAccelerate,
                animateScale: false,
                animateTranslation: false);

            if (card != null && cardTrack != null)
            {
                var cardComp = card.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(card) : null;
                if (cardComp != null)
                {
                    if (card.Bounds.Width > 0 && card.Bounds.Height > 0)
                        cardComp.CenterPoint = new Vector3D(card.Bounds.Width * 0.5, card.Bounds.Height * 0.5, 0);

                    Vector3D fromTrans;
                    Vector3D fromScale;
                    double cardFromOp;
                    if (cardTrack.IsAnimating)
                    {
                        SampleCurrent(cardTrack, out fromTrans, out fromScale, out cardFromOp);
                    }
                    else
                    {
                        fromTrans = ZeroTranslation;
                        fromScale = UnitScale;
                        cardFromOp = 1.0;
                    }

                    StartCompositeMotion(
                        card,
                        cardComp,
                        cardTrack,
                        cardGen,
                        exitMs,
                        exitMs,
                        fromTrans,
                        new Vector3D(0, 14, 0),
                        fromScale,
                        new Vector3D(0.935, 0.935, 1.0),
                        cardFromOp,
                        0.0,
                        ExitAccelerate,
                        ExitAccelerate,
                        animateScale: true,
                        animateTranslation: true);
                }
            }

            _ = FinishExitAfterAsync(overlay, track, card, cardTrack, gen, ovComp.Compositor, exitMs);
        }
    }

    private static Control? ResolveModalCard(Control overlay)
    {
        if (overlay is Panel panel && panel.Children.Count == 1 && panel.Children[0] is Control child)
            return child;
        if (overlay is Decorator decorator && decorator.Child is Control decChild)
            return decChild;
        return null;
    }

    /// <summary>
    /// Interruptible slide/dissolve transition for inspector drawers and sliding panels (e.g. InstanceDetailsSidebar).
    /// </summary>
    public static void AnimateSlidePanel(
        Control? panel,
        bool isOpen,
        double slideX = 84,
        double slideY = 0,
        int enterMs = 285,
        int exitMs = 190)
    {
        if (panel == null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => AnimateSlidePanel(panel, isOpen, slideX, slideY, enterMs, exitMs));
            return;
        }

        var category = ResolveCategory(panel, MotionCategory.Sidebars);
        var track = GetOrCreateTrack(panel);
        track.Category = category;
        track.ControlsVisibility = true;
        CancelPending(track);

        if (!track.HasInitializedOpen)
        {
            track.HasInitializedOpen = true;
            if (!isOpen)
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
        track.IsOpen = isOpen;

        if (!IsCategoryEnabled(category))
        {
            panel.IsVisible = isOpen;
            panel.IsHitTestVisible = isOpen;
            SnapToRest(panel, track);
            return;
        }

        if (isOpen)
        {
            panel.IsVisible = true;
            panel.IsHitTestVisible = true;

            RunWhenReady(panel, track, gen, needsBounds: false, (ctrl, comp) =>
            {
                if (!IsCategoryEnabled(category) || track.Generation != gen || !track.IsOpen)
                {
                    if (!IsCategoryEnabled(category))
                    {
                        panel.IsVisible = track.IsOpen;
                        panel.IsHitTestVisible = track.IsOpen;
                        SnapToRest(panel, track);
                    }
                    return;
                }

                Vector3D fromTrans;
                double fromOp;
                if (track.IsAnimating)
                {
                    SampleCurrent(track, out fromTrans, out _, out fromOp);
                }
                else
                {
                    fromTrans = new Vector3D(slideX, slideY, 0);
                    fromOp = 0.0;
                }

                int ms = ScaledDuration(enterMs, 1.0 - fromOp, 0.25);
                int opMs = Math.Clamp((int)Math.Round(ms * 0.85), 150, 250);
                StartCompositeMotion(
                    ctrl,
                    comp,
                    track,
                    gen,
                    ms,
                    opMs,
                    fromTrans,
                    ZeroTranslation,
                    UnitScale,
                    UnitScale,
                    fromOp,
                    1.0,
                    SpatialGlide,
                    SilkFade,
                    animateScale: false,
                    animateTranslation: true);
            });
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

            Vector3D fromTrans;
            double fromOp;
            if (track.IsAnimating)
            {
                SampleCurrent(track, out fromTrans, out _, out fromOp);
            }
            else
            {
                fromTrans = ZeroTranslation;
                fromOp = 1.0;
            }

            int ms = ScaledDuration(exitMs, fromOp, 0.3);
            StartCompositeMotion(
                panel,
                comp,
                track,
                gen,
                ms,
                ms,
                fromTrans,
                new Vector3D(slideX * 0.85, slideY * 0.85, 0),
                UnitScale,
                UnitScale,
                fromOp,
                0.0,
                ExitAccelerate,
                ExitAccelerate,
                animateScale: false,
                animateTranslation: true);

            _ = FinishExitAfterAsync(panel, track, null, null, gen, comp.Compositor, ms);
        }
    }

    /// <summary>
    /// Expressive centered spring reveal &amp; smooth dismiss for floating toast notifications.
    /// </summary>
    public static void HandleToastOpenChanged(Control? toast, bool isVisible)
    {
        if (toast == null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => HandleToastOpenChanged(toast, isVisible));
            return;
        }

        var category = ResolveCategory(toast, MotionCategory.Popups);
        var track = GetOrCreateTrack(toast);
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
                toast.IsVisible = false;
                toast.Opacity = 1.0;
                return;
            }
        }

        uint gen = ++track.Generation;
        track.IsOpen = isVisible;

        if (!IsCategoryEnabled(category))
        {
            toast.IsVisible = isVisible;
            SnapToRest(toast, track);
            return;
        }

        if (isVisible)
        {
            toast.IsVisible = true;
            RunWhenReady(toast, track, gen, needsBounds: true, (ctrl, comp) =>
            {
                if (!IsCategoryEnabled(category) || track.Generation != gen || !track.IsOpen)
                {
                    if (!IsCategoryEnabled(category))
                    {
                        toast.IsVisible = track.IsOpen;
                        SnapToRest(toast, track);
                    }
                    return;
                }

                if (ctrl.Bounds.Width > 0 && ctrl.Bounds.Height > 0)
                    comp.CenterPoint = new Vector3D(ctrl.Bounds.Width * 0.5, ctrl.Bounds.Height * 0.5, 0);

                Vector3D fromTrans;
                Vector3D fromScale;
                double fromOp;
                if (track.IsAnimating)
                {
                    SampleCurrent(track, out fromTrans, out fromScale, out fromOp);
                }
                else
                {
                    fromTrans = new Vector3D(0, 24, 0);
                    fromScale = new Vector3D(0.91, 0.91, 1.0);
                    fromOp = 0.0;
                }

                int ms = ScaledDuration(275, 1.0 - fromOp, 0.25);
                int opMs = Math.Clamp((int)Math.Round(ms * 0.78), 140, 215);
                StartCompositeMotion(
                    ctrl,
                    comp,
                    track,
                    gen,
                    ms,
                    opMs,
                    fromTrans,
                    ZeroTranslation,
                    fromScale,
                    UnitScale,
                    fromOp,
                    1.0,
                    SheetSpring,
                    SilkFade,
                    animateScale: true,
                    animateTranslation: true);
            });
        }
        else
        {
            var comp = toast.IsAttachedToVisualTree() ? ElementComposition.GetElementVisual(toast) : null;
            if (!toast.IsVisible || comp == null)
            {
                toast.IsVisible = false;
                SnapToRest(toast, track);
                return;
            }

            if (toast.Bounds.Width > 0 && toast.Bounds.Height > 0)
                comp.CenterPoint = new Vector3D(toast.Bounds.Width * 0.5, toast.Bounds.Height * 0.5, 0);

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

            int ms = ScaledDuration(180, fromOp, 0.3);
            StartCompositeMotion(
                toast,
                comp,
                track,
                gen,
                ms,
                ms,
                fromTrans,
                new Vector3D(0, 14, 0),
                fromScale,
                new Vector3D(0.95, 0.95, 1.0),
                fromOp,
                0.0,
                ExitAccelerate,
                ExitAccelerate,
                animateScale: true,
                animateTranslation: true);

            _ = FinishExitAfterAsync(toast, track, null, null, gen, comp.Compositor, ms);
        }
    }
}
