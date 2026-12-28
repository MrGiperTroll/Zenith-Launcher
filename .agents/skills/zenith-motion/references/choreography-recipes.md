# Native Choreography Recipes (Spotify / Gemini Feel in Avalonia 12)

Translate motion *principles* (rhythm, spatial continuity, restraint) directly into Avalonia 12 + `ZenithMotion`—never import web CSS/Framer/GSAP assumptions.

## 1. Visual Character
- **Spotify-like clarity**: Crisp response on hover/selection (`150ms`), smooth directional transitions between peer views, quiet surfaces where content settles into place rather than bouncing.
- **Gemini-like calm**: Decisive fast start with long silky deceleration (`SpatialGlide` / `FluidEnter`), opacity completing slightly earlier than spatial travel (`0.72–0.90x` duration) so text becomes readable before motion stops.
- **Flat-minimalist guardrail**: Keep travel compact (`4–14px` for subtle vertical lifts, `44px` for internal tabs, `84–96px` for drawers/catalog swipes). Never overshoot violently or add blur/glow sweeps.

## 2. Common Recipes

### Peer Navigation & Catalog Category Swipes
- Compute `directionSign = Math.Sign(newTabIndex - oldTabIndex)`.
- Reset scroll offset synchronously (`scrollViewer.Offset = Vector.Zero`).
- Call `ZenithMotion.AnimateCatalogSwipe(contentControl, directionSign)` for top-level catalog categories or `ZenithMotion.AnimateDirectionalTab(contentControl, directionSign)` for internal tabs.
- When `directionSign == 0` (same-index reload), skip horizontal slide and use a calm opacity/depth settle.

### Skeleton → Real Data Cross-Swap
- Avoid sliding newly fetched cards from the side—they replace an already-framed slot.
- Use `ZenithMotion.AnimateOpacityReveal(realContentHost, durationMs: 200)` (pure opacity, zero translation, `startScale: 1.0`).

### Modal & Floating Toast Choreography
- Bind `anim:ZenithMotion.ModalOpen="{CompiledBinding IsOpen}"` on the backdrop container wrapping a single card child.
- Backdrop fades with `FluidEnter` (`240ms`), card uses `SheetSpring` (`315ms`, `offsetY: 24`, `startScale: 0.905`) with faster opacity (`~0.72x`), and both exit rapidly with `ExitAccelerate` (`185ms`).
- Avoid triggering modal animations on initial closed state (`HasInitializedOpen` already guards this in `ZenithMotion`).

### Progressive Disclosure (Accordions & Inline Settings)
- Pair `anim:ZenithMotion.ExpandOpen="{CompiledBinding IsExpanded}"` with `anim:ZenithMotion.ChevronExpanded="{CompiledBinding IsExpanded}"` (add `ChevronExpandedAngle="90"` for right-pointing chevrons).
- Keep inner content free of competing fade animations.

### Compact Card-Level Tab Content Swap
- Bind `anim:ZenithMotion.TabSwitchKey="{CompiledBinding SelectedTabKey}"` on the container holding tab-dependent content so height interpolates smoothly (`170ms`) without vertical layout jumps across sibling cards.

### Hover & Interactive State Feedback
- Attach one of the O(1) resource keys via `Transitions="{DynamicResource MotionCtrlBgTransitions}"` (or `MotionCtrlBgFgTransitions` / `MotionBorderBgBorderTransitions`).
- Never bind `ScaleTransform` on `:pointerover` or `:pressed`; keep `RenderTransform="none"` on `:pressed`.

### Smooth Wheel Scrolling on Virtualized Lists
- Call `SmoothScrollBehavior.Attach(host)` once during initialization.
- Keep `ScrollViewer.VerticalScrollBarVisibility="Visible"` so scrollbar gutter width never shifts layout when items filter or load.

## 3. Avalonia 12 Composition Safety Checklist
When extending `ZenithMotion` directly (only if existing helpers cannot express the transition):
1. **Wait for valid layout**: Gate `CenterPoint` and `Scale` animations behind `RunWhenReady(..., needsBounds: true)` so scaling never pivots around `(0, 0)`.
2. **Keep `Opacity` on VSync**: Use `StartOpacityFade` (`TopLevel.RequestAnimationFrame`) rather than composition opacity keyframes, which can be clobbered by `CompositingRenderer` property syncs.
3. **Always support cancellation**: Increment `track.Generation`, call `CancelPending(track)`, stop named composition animations (`"Translation"`, `"Scale"`, `"Opacity"`), and call `SnapToRest` when disabled or detached.
4. **No leaked strong references**: Store per-control animation state in `ConditionalWeakTable<Control, MotionTrack>` and prune dead `WeakReference<Control>` entries.
5. **Respect UI thread**: Marshal public entry points with `Dispatcher.UIThread.CheckAccess()` / `Post`.
6. **Avoid `Task.Delay`-driven per-frame loops**: Use `TopLevel.RequestAnimationFrame` with monotonic `Stopwatch.GetTimestamp()` elapsed time for frame-driven updates.
7. **Always test rapid reversal**: Spam-toggle open/close and switch tabs faster than `durationMs`; final state must match the latest logical state with `IsHitTestVisible` consistent with `IsVisible`.
