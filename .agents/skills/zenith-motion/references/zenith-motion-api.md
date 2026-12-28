# ZenithMotion & UI Animation API Reference

Source of truth: `UI/Animations/` (Avalonia 12, `net10.0-windows`).

## Files
- `UiFx.cs` — thin compatibility facade over `ZenithMotion`.
- `ZenithMotion.cs` — window registration, O(1) hover resources, toggles, entrance/tab/swipe methods, `TabSwitchKey`.
- `ZenithMotion.Properties.cs` — attached properties, `MotionCategory`, easing curves, `MotionTrack` state.
- `ZenithMotion.Core.cs` — `RunWhenReady`, `StartCompositeMotion`, VSync `StartOpacityFade`, `SampleCurrent`, `SnapToRest`, cancellation.
- `ZenithMotion.ModalsAndPanels.cs` — `HandleModalOpenChanged`, `AnimateSlidePanel`, `HandleToastOpenChanged`.
- `ZenithMotion.PopupsAndExpanders.cs` — `RevealOnAttach`, `SubmenuPopupMotion`, `HandleSubmenuPanelOpenChanged`, `HandleExpandOpenChanged`, `HandleChevronExpandedChanged`.
- `SmoothScrollBehavior.cs` — VSync wheel scroller compatible with `VirtualizingStackPanel`.

## Motion Categories
```csharp
public enum MotionCategory
{
    Auto,
    PageAndCatalog,
    InternalTabs,
    Modals,
    Sidebars,
    Popups
}
```
Control any element's toggle bucket via `anim:ZenithMotion.Category="InternalTabs"`.

## Attached Properties (AXAML)
| Property | Type | Default | Purpose / Default Category |
| --- | --- | --- | --- |
| `ModalOpen` | `bool` | `false` | Backdrop fade + card spring reveal/dismiss (`Modals`). Resolves single child of `Panel` or `Decorator`. |
| `SlidePanelOpen` | `bool` | `false` | Edge drawer slide + opacity (`Sidebars`, default `slideX: 84`, `enterMs: 285`, `exitMs: 190`). |
| `ToastOpen` | `bool` | `false` | Centered spring toast reveal/dismiss (`Popups`). |
| `RevealOnAttach` | `bool` | `false` | Subtle drop-in (`offsetY: -8`, `startScale: 0.95`, `205ms`) when attached (`Popups`). |
| `SubmenuPopupMotion` | `bool` (`Popup`) | `false` | Styles popup border and animates child on `Opened` (`offsetX: -6`, `135ms`, `Popups`). |
| `SubmenuPanelOpen` | `bool` | `false` | Inline side submenu panel (`135ms` in / `105ms` out, `Popups`). |
| `ExpandOpen` | `bool` | `true` | Accordion `MaxHeight` + `Opacity` + `-4px` subtle shift (`185ms` in / `165ms` out, `InternalTabs`), then releases `MaxHeight` to `Infinity`. |
| `ChevronExpanded` | `bool` | `false` | Smooth `RotateTransform.Angle` transition (`175ms`, `InternalTabs`). |
| `ChevronExpandedAngle` | `double` | `180.0` | Target angle when expanded (set `90` for right-pointing chevrons). |
| `TabSwitchKey` | `string?` | `null` | Smooth height + opacity + `4px` shift when a container's tab key changes (`170ms`, `InternalTabs`). |
| `Category` | `MotionCategory` | `Auto` | Overrides default toggle category on a control. |

## Static Methods (C#)
```csharp
// Registration & config
ZenithMotion.RegisterWindow(Window window);
ZenithMotion.ApplyHoverTransitionResources(bool enabled, Application? app = null);
ZenithMotion.SetEnabled(bool enabled);
ZenithMotion.Configure(bool masterEnabled, bool pageTransitions, bool tabTransitions,
                       bool modals, bool sidebars, bool popups, bool smoothScroll);
bool ZenithMotion.IsCategoryEnabled(MotionCategory category);

// View / catalog / tab transitions
ZenithMotion.AnimateEntrance(Control? control, double offsetX = 0, double offsetY = 0,
                             double startScale = 0.96, double startOpacity = 0.0,
                             int durationMs = 280,
                             MotionCategory category = MotionCategory.PageAndCatalog);
ZenithMotion.AnimateCatalogSwipe(Control? control, int directionSign, int durationMs = 310);
ZenithMotion.AnimateOpacityReveal(Control? control, int durationMs = 200);
ZenithMotion.AnimateDirectionalTab(Control? control, int directionSign,
                                   double distance = 44.0, int durationMs = 280);
ZenithMotion.TransitionTab(Control? control, double offsetX = 0, double offsetY = 0,
                           double startOpacity = 0.0, int durationMs = 275);

// Panel / visibility / lifecycle
ZenithMotion.AnimateSlidePanel(Control? panel, bool isOpen, double slideX = 84,
                               double slideY = 0, int enterMs = 285, int exitMs = 190);
ZenithMotion.SyncVisibilityImmediate(Control? control, bool isVisible);
ZenithMotion.CancelControl(Control? control);

// Compatibility facade
UiFx.FadeIn(Visual visual, int ms = 275, double slideY = 0, double startScale = 0.96);
UiFx.FadeInNow(Visual visual, int ms = 275, double slideY = 0, double startScale = 0.96);
UiFx.MicroTabFade(Visual visual);

// Smooth wheel scrolling (independent of UI transition toggles)
SmoothScrollBehavior.Attach(Control host, double wheelStep = 72.0, double damping = 16.0);
```

## O(1) Hover Transition Resource Keys
All use `BrushTransition` (`150ms`, `SplineEasing(0.16, 1.0, 0.3, 1.0)`) and collapse to an empty `Transitions` instance when motion is disabled:
- `MotionCtrlBgTransitions` (`TemplatedControl.Background`)
- `MotionCtrlBgFgTransitions` (`TemplatedControl.Background` + `Foreground`)
- `MotionCtrlBgBorderTransitions` (`TemplatedControl.Background` + `BorderBrush`)
- `MotionBorderBgTransitions` (`Border.Background`)
- `MotionBorderBgBorderTransitions` (`Border.Background` + `Border.BorderBrush`)
- `MotionPresenterBgTransitions` (`ContentPresenter.Background`)

## Easing Curves in `ZenithMotion.Properties.cs`
| Field | Definition | Role |
| --- | --- | --- |
| `FluidEnter` | `SplineEasing(0.22, 1.0, 0.36, 1.0)` | General entrances, backdrop open, expanders, chevrons, tab height |
| `SpatialGlide` | `SplineEasing(0.16, 1.0, 0.3, 1.0)` | Longer slides (`>= 16px`), sidebars, catalog swipes, hover brushes |
| `SoftTabCurve` | `SplineEasing(0.24, 1.0, 0.42, 1.0)` | Internal tab spatial settle |
| `SilkFade` | `SplineEasing(0.25, 0.92, 0.38, 1.0)` | General VSync opacity dissolve (slightly faster than spatial track) |
| `SoftTabFade` | `SplineEasing(0.28, 0.92, 0.42, 1.0)` | Internal tab opacity dissolve |
| `ExitAccelerate` | `SplineEasing(0.4, 0.0, 0.8, 0.25)` | All dismissals / exits |
| `SheetSpring` | `SpringEasing(1.0, 125.0, 18.5, 0.0)` | Modals and floating toasts only |

## Implementation Note
- `ZenithMotion.PopupsAndExpanders.cs` currently applies a hardcoded `BoxShadow` inside `ApplySubmenuPopupStyle`; do not copy that pattern into new code—bind `{DynamicResource PopupBoxShadow}` instead.
