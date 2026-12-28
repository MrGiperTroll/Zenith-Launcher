---
name: zenith-motion
description: Native motion design and animation engineering for Zenith Launcher (C# / .NET 10 / Avalonia 12). Use when adding, tuning, reviewing, or fixing UI transitions, micro-interactions, tab switches, catalog swipes, modals, drawers, popups, expanders, hover states, or scroll behavior inside ZenithLauncher. Do not use for HTML, CSS, JS, or web animations.
---

# Zenith Motion (Avalonia 12 Native)

## Goal
Deliver responsive, interruptible, 100% native desktop motion (Spotify/Gemini level of clarity and rhythm) using Zenith Launcher's existing `ZenithMotion` / `UiFx` / `SmoothScrollBehavior` engine—never HTML/WebView, web animation libraries, or ad-hoc timers.

## Core Decisions

<constraints>
- **Stack**: C# / .NET 10 / Avalonia 12 (`AXAML` + `Avalonia.Rendering.Composition`). Check `UI/Animations/` before introducing new helpers.
- **Reuse first**: Prefer `ZenithMotion` attached properties and static methods over raw `<Style.Animations>` or manual `DispatcherTimer` loops.
- **Interruptibility**: Every open/close or navigation animation must support mid-flight reversal via generation counters and state sampling (`SampleCurrent`), never snapping to start values.
- **Respect user toggles**: Assign a `MotionCategory` (`PageAndCatalog`, `InternalTabs`, `Modals`, `Sidebars`, `Popups`) to every transition. When disabled, snap cleanly to rest (`IsVisible`, `Opacity = 1`, zero `Translation`, unit `Scale`).
- **Flat-minimalist boundaries** (`PROJECT.md` / `anti-ai-slop-ui`):
  - Never apply `RenderTransform="scale(...)"` on `:pointerover` or `:pressed` for buttons, tabs, nav items, or list rows. Enforce `RenderTransform="none"` on `:pressed`.
  - Subtle centered depth scale (`0.905–0.986`) is allowed **only** for spatial entrances/exits managed by `ZenithMotion` (views, modals, toasts, popups), never for interactive hover/press.
  - No blur/glassmorphism, neon glows, decorative gradients, or ambient idle loops on work surfaces.
  - Always use `{DynamicResource ...}` for brushes and shadows—never hardcoded hex colors in code or styles.
- **Performance & layout stability**:
  - Animate `Translation` and `Scale` via `ElementComposition.GetElementVisual` on the render thread.
  - Keep `Opacity` on `TopLevel.RequestAnimationFrame` (as `ZenithMotion.StartOpacityFade` does) so `CompositingRenderer` syncs never drop fades.
  - Never animate `Width`, `Height`, or `Margin` for view/tab entrances or catalog cards; bounded height animation is reserved for accordions (`ExpandOpen`) and compact card-tab swaps (`TabSwitchKey`).
  - Keep `UseLayoutRounding="True"` and `ScrollViewer.VerticalScrollBarVisibility="Visible"` on dynamic lists.
  - Reset scroll offset synchronously (`Offset = Vector.Zero`) on view/tab switches rather than posting deferred dispatches.
</constraints>

## Motion Budget

| Interaction | Frequency | Target Duration | Curve / Engine |
| --- | --- | --- | --- |
| Hover / background / border feedback | Very high | `150ms` | `{DynamicResource MotionCtrlBgTransitions}` (and sibling O(1) keys) |
| Submenu / inline side panel open / close | High | `135ms` in / `105ms` out | `ZenithMotion.SubmenuPopupMotion` / `SubmenuPanelOpen` |
| Accordion expand / collapse & chevron | High | `185ms` in / `165ms` out; chevron `175ms` | `ZenithMotion.ExpandOpen` + `ChevronExpanded` |
| Skeleton → loaded content reveal | Medium | `200ms` (opacity only) | `ZenithMotion.AnimateOpacityReveal` |
| Internal tabs (Settings, Edit Instance, Details) | Medium | `275–280ms` | `ZenithMotion.AnimateDirectionalTab` / `TransitionTab` / `TabSwitchKey` |
| Page entrance / catalog category swipe | Medium | `280–310ms` | `ZenithMotion.AnimateEntrance` / `AnimateCatalogSwipe` |
| Side drawer / inspector panel | Low–Medium | `285ms` in / `190ms` out | `ZenithMotion.SlidePanelOpen` / `AnimateSlidePanel` |
| Modal & floating toast | Low | `315ms` / `275ms` in; `185ms` / `180ms` out | `ZenithMotion.ModalOpen` / `ToastOpen` |
| Wheel scrolling | Continuous | Damping `16.0`, step `72.0` | `SmoothScrollBehavior.Attach` |

**Rules of thumb**:
- **Asymmetric timing**: Exits are ~25–35% faster than entrances and use `ExitAccelerate`.
- **Frequency filter**: High-frequency actions stay crisp (`<= 150ms`, zero travel or bounce). Expressive motion belongs to low-frequency state shifts (modals, drawers, first view reveal).
- **Direction matches mental model**: Sibling tabs/categories slide horizontally according to `directionSign`; panels slide from their edge; modals/toasts rise subtly with soft damping.
- **No double transitions**: Do not combine `UiFx.FadeIn` with an attached `ZenithMotion.*` property on the same control.
- **Hard ceiling**: Keep functional desktop transitions `<= 320ms` (unless the user explicitly asks otherwise).

## On-Demand References
Load only the file needed for the current task:
- Need exact attached properties, method signatures, resource keys, or curves? Read [references/zenith-motion-api.md](references/zenith-motion-api.md).
- Designing or refining motion feel, stagger rules, Spotify/Gemini-style transitions, or Avalonia 12 composition recipes? Read [references/choreography-recipes.md](references/choreography-recipes.md).

## Acceptance Criteria
Before completing a motion change inside `ZenithLauncher`:
1. Confirm the transition uses `ZenithMotion` / `UiFx` / `SmoothScrollBehavior` (or extends the engine cleanly) with the right `MotionCategory`.
2. Verify mid-flight interruption (rapid toggle / rapid tab switch) produces no visual snap, stuck `IsVisible`, stuck `Opacity`, or hit-test lockout.
3. Verify behavior when the category toggle or master toggle is off (instant rest state, no leaked pending handlers or `MaxHeight` clamps).
4. Verify no hover/press `scale(...)`, no hardcoded colors, and no layout thrash on virtualized lists.
5. Run the repository checks in AGENTS.md. Report untested interactions explicitly.
