---
name: avalonia-dev
description: Build and modify Avalonia AXAML views, styles, compiled bindings, and CommunityToolkit.Mvvm ViewModels in Zenith Launcher while enforcing dynamic theming, all-locale parity, and zero-warning builds.
---

# Avalonia Dev (Zenith Launcher)

## When to Use
- Creating or editing any `.axaml` view, style, template, or resource dictionary in `ZenithLauncher`.
- Creating or editing any `*ViewModel.cs` or code-behind `.axaml.cs`.
- Adding or changing user-facing strings, icons, flyouts, or interactive controls.

## Mandatory Rules
1. **Dynamic Theme Tokens Only**
   - Every brush, font, and popup shadow MUST use `{DynamicResource ...}` (`{DynamicResource AccentBrush}`, `{DynamicResource SurfaceBrush}`, `{DynamicResource AppFontFamily}`, `{DynamicResource PopupBoxShadow}`).
   - Zero `{StaticResource *Brush}` references and zero literal HEX/named colors in AXAML or C# view logic.
2. **Avalonia 12 & Layout Invariants**
   - Find and reuse the actual Zenith class/template used by the equivalent control. Ordinary setting selects use the `darkCombo` pattern; rich custom filters use the shared filter/flyout pattern. No raw platform-default appearance, C# visual look-alikes or one-off replacement templates when an existing style fits.
   - Declare `x:DataType` on each view and DataTemplate with a known data context. Verify binding compilation separately as described in PROJECT.md.
   - Set `UseLayoutRounding="True"` on views and custom chrome/card containers.
   - Set `RenderTransform="none"` on `:pressed` states to prevent jitter/blurry text.
   - Use vector `PathIcon` / `StreamGeometry` icons instead of raw Unicode arrows or emoji glyphs.
   - Preserve the existing `Installed -> Delete` hover swap behavior in catalog/mod cards unless explicitly asked to change it.
3. **MVVM & Async Discipline**
   - Use `CommunityToolkit.Mvvm` (`[ObservableProperty]`, `[RelayCommand]`).
   - Never call `.Result`, `.Wait()`, or `.GetAwaiter().GetResult()`, and never leave empty `catch {}` blocks.
   - Guard UI collection/property updates from background threads via `Dispatcher.UIThread.Post(...)`.
4. **Localization and checks**
   - Follow PROJECT.md for control patterns and locale parity. Update every dictionary covered by ReleaseLocalizationTests. Check real translations as well as format arguments.
   - Inspect the diff for literal colors and static brush references. Report existing exceptions separately. Reuse sibling styles and keep the change focused.
   - Trace each changed action from the displayed choice and its command parameter to the service input and actual saved/downloaded/launched result. A result list matching a filter does not prove a subsequent install uses the selected version. Test both when relevant.
   - Capture the intended target before asynchronous work; cancel or invalidate stale requests when context changes. A slow completion must not overwrite the newer view or act on a new target.
   - Follow AGENTS.md for builds and tests and zenith-ui-review for visual checks.
