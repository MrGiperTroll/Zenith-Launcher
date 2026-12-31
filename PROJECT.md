# Zenith Launcher project reference

Read [AGENTS.md](AGENTS.md) for workflow, checks and skills. Paths are relative to the directory containing ZenithLauncher.csproj. Check actual definitions before reusing any example.

## 1. Dynamic Theming & Resource Tokens (`ZenithTheme`)

- **Flat minimalism** — preserve the default violet accent `#8B5CF6` in the theme palette. Use `{DynamicResource AccentBrush}` in controls and respect user overrides. No decorative gradients, glass, glows, layered shadows or pill redesigns. Use existing styles and spacing. Verify light, dark and custom themes, keyboard focus and live theme switching.

The launcher is designed for full theme extensibility and custom user themes (both present and future). Hardcoding colors creates unchangeable visual artifacts that break custom theme contrast, legibility, and aesthetics.

- **Absolute Ban on Hardcoded Colors**: NEVER hardcode literal HEX color strings, RGB values, or unlinked brushes (e.g. `#121214`, `#1E1E22`, `#FFFFFF`, `Black`, `White`) directly in controls, XAML attributes (`Background`, `Foreground`, `BorderBrush`, `Fill`), templates, or C# view logic.
- **DynamicResource Mandatory**: All theme colors, brushes, and surfaces MUST strictly be referenced using `{DynamicResource <TokenName>}` (never `{StaticResource}`) so that runtime palette recalculations and custom themes (`ZenithTheme.Apply`) immediately propagate across the entire visual tree without requiring application restarts.
- **Theme Token Reference**:
  - **Surfaces**: `BgBrush`, `SidebarBgBrush`, `SurfaceBrush`, `ContentSurfaceBrush`, `CardBrush`, `CardAltBrush`, `PanelBrush`, `FieldBrush`, `InputFocusBrush`, `ChipBrush`, `IconChipBrush`, `LogSidebarBrush`.
  - **Accents**: `AccentBrush`, `AccentBrushHover`, `AccentPressed`, `OnAccentBrush`, `AccentSoftBrush`, `AccentDimBrush`, `AccentBorderBrush`, `AccentTranslucentBrush`.
  - **Borders**: `BorderDarkBrush`, `BorderStrongBrush`, `BorderCardSoftBrush`, `BorderInputBrush`, `BorderHoverBrush`, `BorderEditorBrush`, `BorderIconBrush`, `BorderSoftBrush`.
  - **Text**: `TextPrimaryBrush`, `TextSecondaryBrush`, `TextSoftBrush`, `TextLabelBrush`, `TextMutedBrush`, `TextSubtleBrush`, `TextFaintBrush`, `TextPlaceholderBrush`, `TextCaptionBrush`, `TextDisabledBrush`.
  - **Typography**: Always reference `{DynamicResource AppFontFamily}` for text controls to support dynamic font switching (System, Serif, Monospace, Minecraft, custom fonts).

---

## 2. Control Styling & Interaction Standards

- **Button Classes**:
  - Primary actions: `.primaryBtn` (illuminates with `AccentBrushHover` on pointer-over, foreground `OnAccentBrush`).
  - Subordinate actions: `.subBtn` (hover foreground `TextPrimaryBrush`, icon `AccentBrush`).
  - Destructive actions: `.dangerBtn` (`DangerBrush`, `DangerLightBrush`, `DangerBgDeepBrush`).
  - Navigation/Tabs: `.sideTab`, `.catalogTabBtn`, `.sourceTabBtn`, `.railBtn`, `.navBtn`, `.menuBarBtn`, `.captionBtn`.
- **No Pressed Squishing**: Interactive buttons and tabs must enforce `RenderTransform="none"` on `:pressed` to prevent visual deformation.
- **No Nested Buttons** — use sibling buttons with independent commands, accessible names, keyboard activation and visible focus. A pointer-only `Border` cannot replace a button.
- **Reuse Zenith controls first (no platform-default appearance)**: Before adding or changing a selector, slider, switch, popup, or button, find the equivalent working Zenith control in adjacent views and `Themes/Controls`, then reuse its class/template, spacing, theme tokens, selection, keyboard and motion behavior. For ordinary settings selectors use the existing `ComboBox.darkCombo` pattern (e.g. launch behavior in `SettingsSystemTab.axaml`); for rich catalog filters use the existing `filterDropdownBtn` / `flyoutOptionBtn` single-surface flyout pattern. Never introduce a raw/default control, local look-alike, or a second popup style unnecessarily. If no existing control fits, extend the shared design system and verify the real closed/open states in light and dark themes.
- **No Double Backings/Borders on Popups & Flyouts**: Never wrap a `Flyout` content panel in a second bordered container when `FlyoutPresenter` already provides a container border/padding. Style `Flyout.FlyoutPresenterTheme` cleanly (`Padding="0"` or directly apply the single surface/border on `FlyoutPresenter`) so popups have one surface and one border.
- **No Gratuitous Hairline Separators**: Do not insert subtle thin separator lines inside tray menus, modal headers, or compact flyout lists when spacing alone clearly separates items.
- **No Redundant Modal Headings**: Do not add obvious redundant header titles (such as `"Import instances"` or `"Add to Instance"`) inside secondary modals opened directly from a self-explanatory action button; show only genuine context/subtitles when needed alongside the close control.
- **No Unsolicited Icons, Dots, or Checkmarks**: NEVER add decorative glyphs, status checkmarks, colored indicator dots, or icons into status buttons (such as `Installed`), labels, chips, or headers unless the user explicitly asks for an icon there.
- **Motion** — use UI/Animations/ZenithMotion and its UiFx facade. Follow the zenith-motion skill for spatial transitions, interruption and disabled states. Never stack two transitions on one target.

---

## 3. Layout Stability & Anti-Jitter Protocols

- **Layout Rounding**: Enforce `UseLayoutRounding="True"` on `<Window>`, root containers, `LayoutTransformControl`, and view panes to snap coordinates to physical pixels.
- **No Interactive Scale**: Never apply `RenderTransform="scale(...)"` to tabs, list items, or navigation controls on `:pointerover` or `:pressed`.
- **Dynamic Content Margins**: When conditionally displaying labels in `Auto` grid rows/columns, bind visibility using `IsNotEmpty` instead of `IsNotNull` to ensure empty strings do not reserve layout margin space.
- **Explicit Image Dimensions**: Always declare explicit `Width` and `Height` (or rigid container bounds) on dynamic and asynchronously loaded images/icons (mod icons, avatars, thumbnails) before loading to prevent layout shifts.
- **Scrollbar Gutter Stability**: Set `ScrollViewer.VerticalScrollBarVisibility="Visible"` on dynamic item lists and catalogs to prevent horizontal recalculations when scrollbars toggle.
- **Synchronous Scroll Reset**: Synchronously execute `Offset = Vector.Zero` on view/tab transitions instead of queuing deferred post-render dispatches.
- **Tabular Figures** — keep `{DynamicResource AppFontFamily}` for live metrics. Use `FontFeatures="+tnum"` when supported and reserve enough width for the longest formatted value.

## Services and localization

Use Services/L10n.cs and Services/Localization/Locales/ as the language inventory. ReleaseLocalizationTests checks En, Uk, Ru, Tr, De, Fr, Es, PtBr, Pl and the extra Tlh dictionary. On additions, edits, renames and removals, supply real translations, preserve indices, alignment and format specifiers and check duplicate keys. Fallback does not count. Update registration and test coverage together when adding languages.

- **MVVM Framework**: Built on `CommunityToolkit.Mvvm` (`ObservableObject`, `[ObservableProperty]`, `[RelayCommand]`).
- **Compiled Bindings** — always declare the correct `x:DataType` on Views, Windows and DataTemplates. Verify compiled bindings are enabled via `AvaloniaUseCompiledBindingsByDefault`, `x:CompileBindings` or explicit `{CompiledBinding ...}`. Type declarations alone do not enable compilation.
- **Localization (L10n)**: Never hardcode user-facing strings in XAML. Use `{l10n:Tr <key>}` in XAML and `L10n.T("<key>")` in C# code.
- **Java** — resolve the profile mode before global settings. Preserve explicit paths and separate slots for 8/11/16/17/21/25. Validate the actual major version against the requested runtime. Stage Adoptium installs per major and publish only after a successful version probe. Failure or cancellation must preserve the working installation and settings.
- **Mod replacement** — validate the staged replacement first. Move the old `.jar` to a unique backup under `<instance>/.zenith_backups/mods/` outside `mods/` before atomic replacement. Never overwrite a backup or proceed if backup fails. Restore the original on failure or cancellation and report any recovery failure with its backup path.
- **Plugin lifecycle** — use passive JS AST / PE metadata inspection before trust. Never execute plugin code before approval. Load .NET plugins in a collectible `AssemblyLoadContext` (ALC). On disable, reload or failed initialization run `PluginLifecycleScope.ExecuteRollback` before disposal and ALC unload. Cancel lifetime work, undo UI changes, release registrations, event handlers, timers and host references. Verify repeated reload leaves no duplicate hooks or retained contexts.
- **Logging**: Use `LauncherLog.Info(...)`, `LauncherLog.Warn(...)`, `LauncherLog.Error(...)` instead of raw console output.
- **File System Paths**: Use `ZenithPaths` (`ZenithPaths.AppDataDir`, `ZenithPaths.ConfigFilePath`, `ZenithPaths.CrashLogPath`) for all launcher path operations.

## Plugin distribution

Keep PLUGINS_AI_GUIDE.md external to the single-file executable with ExcludeFromSingleFile and PreserveNewest. Preserve SHA-256 based synchronization through PluginManager.SyncPluginsGuideFile() into the user plugins directory. Check installer/Build-Installer.ps1 and installer/setup.iss for inclusion of the guide, ZenithLauncher.PluginApi.dll and bundled plugins.

## Player-facing documentation

Write README, changelog and release copy in plain language. Describe what a player can do or what changed in a specific situation. Avoid marketing filler, implementation jargon, internal class names, raw commit IDs and test counts in product copy. Keep technical requirements precise. Follow the windows-release skill for packaging and notes.

## Windows release signing

Follow [docs/CODE_SIGNING.md](docs/CODE_SIGNING.md) and the [windows-release skill](.agents/skills/windows-release/SKILL.md).
