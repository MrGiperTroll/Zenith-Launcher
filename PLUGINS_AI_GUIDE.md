# ZenithLauncher Plugins — Technical Reference for AI Agents

Self-contained specification for authoring `.js` (Stage 1) and `.dll` (Stage 2) plugins for ZenithLauncher (`.NET 10`, `Avalonia 12.1`, `Jint 4.18.1`).

---

## 1. Format Selection (`.js` vs `.dll`)

| Criterion | JavaScript (`.js`) | Managed .NET (`.dll`) |
|---|---|---|
| Delivery | Single `.js` file (drop in folder or Install) | Compiled `net10.0` assembly referencing `ZenithLauncher.PluginApi` |
| Security model | Capability sandbox (`manifest.permissions` + user trust) | Full process trust (verified via SHA-256) |
| UI capabilities | Declarative settings + block-based `Sidebar`, `HomeWidget`, `InstanceTab`, `InstanceAction`, profile context menu | Arbitrary `Avalonia.Controls.Control` in every slot + Settings + free `Overlay` layer + `MainWindow` access |
| Background execution | `api.timers` (`setTimeout`, `setInterval`) auto-cancelled on unload | Full .NET `Task`, `DispatcherTimer`, custom threads (must dispose cleanly) |
| Dependencies | Built-in `api.*` only (`fs`, `http`, `minecraft`, `accounts`, `config`, `ui`, `timers`) | Full .NET 10 BCL + Avalonia + any bundled NuGet dependencies |
| Hot-reload | Instant edit + Reload | Loaded via `LoadFromStream` into collectible `AssemblyLoadContext` |

**Default choice:** Pick `.js` for lightweight QoL scripts, automations, server monitors, mod-list utilities, and simple dashboards. Pick `.dll` when custom Avalonia controls/canvases, floating overlays, dialogs/windows, native binaries, or third-party NuGet libraries are required.

---

## 2. Discovery, State & Security Lifecycle

- **Plugin directory:** `%AppData%/.zenith/plugins/` (`ZenithPaths.PluginsDir`).
- **State file (protected):** `%AppData%/.zenith/plugins_state.json`. Stores `Enabled`, `TrustAccepted`, SHA-256 `AcceptedHash`, `GrantedPermissions`, `RequestedPermissions`.
- **Passive pre-trust probing:**
  - `.js` files are parsed statically via **Acornima AST** (`export const manifest`, `export const settings`). Zero JS executes before user approval.
  - `.dll` assemblies are inspected via **PE `System.Reflection.Metadata`** for `[ZenithPlugin(...)]` (or `<assembly>.plugin.json` sidecar). The assembly is never loaded into memory prior to trust.
- **Per-plugin storage:** Calling `api.config.*` or `api.fs.dataDir()` (`host.GetPluginDataDir(pluginId)`) resolves cleanly to `%AppData%/.zenith/plugins/<sanitized-plugin-id>/` (`config.json` saved atomically via `AtomicFileWriter`).
- **Re-trust trigger:** Changing the file bytes (SHA-256 mismatch) or adding new capability requests in `manifest.permissions` automatically revokes trust until re-approved in the Trust modal.

---

## 3. JavaScript Plugins (`.js` / Jint 4.18.1)

Scripts run as ES modules (`export const ...`, `export function register(api)`) inside a per-plugin sandboxed `Jint` engine (`Strict` mode, CLR type access disabled, per-call execution limits: 5s timeout, 32 MB allocation limit, 500,000 statements).

### 3.1 Exports

```js
export const manifest = {
    id: "my-plugin-id",          // Unique lowercase slug
    name: "My Plugin",             // Display name
    version: "1.0.0",              // SemVer string
    author: "Author Name",
    description: "Short one-line summary shown in collapsed card.",
    permissions: ["fs.instances", "network"] // Optional capability array
};

export const settings = [
    { key: "enabledFeature", type: "bool", title: "Enable feature", description: "Optional hint", defaultValue: true },
    { key: "serverHost", type: "string", title: "Server host", defaultValue: "play.example.net" },
    { key: "refreshSec", type: "number", title: "Refresh (s)", min: 5, max: 300, step: 5, defaultValue: 30 },
    { key: "mode", type: "select", title: "Mode", options: ["fast", "full"], defaultValue: "fast" },
    { key: "runNow", type: "button", title: "Manual trigger", buttonText: "Run Now" }
];

export function register(api) {
    // Subscribe to hooks, register UI slots, configure timers
}
```

### 3.2 Capability Permissions (`manifest.permissions`)

Base access requires **no declarations** (`api.ui.showToast`, `showDialog`, `copyText`, `api.config.*`, read-only `api.instances.list/getSelected/getById`, `api.account.getActive()`, `api.fs` inside own `dataDir()`, UI slot registration, `api.timers.*`, `api.log.*`).

| Permission | Grants | Audited / Enforced Rules |
|---|---|---|
| `fs.instances` | Read/write/copy/zip/list files inside launcher profile directories and `api.instances.openFolder` | `accounts.json` and `plugins_state.json` always blocked; symlink/junction targets resolved and validated; `..` traversal blocked |
| `fs.full` | Filesystem operations outside plugin/profile folders | Protected files (`accounts.json`, `plugins_state.json`) remain strictly blocked even with `fs.full` |
| `network` | `api.http.get`, `api.http.postJson`, `api.minecraft.pingServer` | `http://` and `https://` only; 2 MB response cap; 15s HTTP timeout |
| `jvm.advanced` | Inject sensitive JVM flags from `onBeforeGameLaunch` | Flags matching `-javaagent`, `-agentlib`, `-agentpath`, `-xx:onerror`, `-xx:onoutofmemoryerror`, `-xbootclasspath` are stripped & logged if denied |
| `accounts.manage` | `api.accounts.list`, `addOffline`, `setActive`, `removeOffline` | Tokens/secrets are never exposed; Microsoft/Ely.by account deletion is forbidden |

### 3.3 Full `api.*` Reference

#### Configuration (`api.config`)
- `api.config.get(key, defaultValue?)` -> saved setting value (`JsonElement` mapped to JS primitive/object/array) or fallback.
- `api.config.set(key, value)` -> persists to `config.json` and syncs the Settings UI control live.
- `api.config.getAll()` -> plain JS object with all stored keys.

#### Instances & Launcher (`api.instances` / aliases `api.profiles`, `api.launcher`)
Instance object fields: `{ id, name, version, loaderType, loaderVersion, path, group, isRunning }`.
- `api.instances.list()` (or `api.launcher.getInstances()`) -> `Instance[]`.
- `api.instances.getSelected()` -> `Instance | null`.
- `api.instances.getById(id)` -> `Instance | null`.
- `api.instances.openFolder(instanceId, subfolder?)` -> opens folder in OS explorer, creating missing folder (`fs.instances`, path escapes blocked).
- `api.launcher.version` -> version string.
- `api.launcher.pluginsDir` -> plugins directory path.

#### Accounts (`api.account` / `api.accounts`)
- `api.account.getActive()` -> `{ username, accountType } | null` (no tokens).
- `api.accounts.list()` (`accounts.manage`) -> `[{ id, username, accountType, isActive }]`.
- `api.accounts.addOffline(username)` (`accounts.manage`) -> `{ id, username, accountType, isActive }`.
- `api.accounts.setActive(idOrUsername)` (`accounts.manage`) -> `boolean`.
- `api.accounts.removeOffline(idOrUsername)` (`accounts.manage`, Offline only) -> `boolean`.

#### UI Notifications & Clipboard (`api.ui`)
- `api.ui.showToast(message)`
- `api.ui.showDialog(title, message)`
- `api.ui.copyText(text)` (alias `copyToClipboard`)
- `api.registerProfileAction({ id, title, run: (instance) => { ... } })` -> adds item under Plugins submenu in right-click profile context menu.

#### UI Slots (`api.ui`)
JS plugins render into UI slots using **declarative block arrays** and update live with `handle.update(blocks)`:
- `const handle = api.ui.addSidebarPage({ id, title, icon?, order?, blocks?, render?: (ctx) => blocks })`
  Adds a navigation tab in the left sidebar (`SidebarNavigationControl`). Unregistering/disabling auto-returns to Home if currently active. `icon` accepts raw SVG path data (`"M..."`).
- `const handle = api.ui.addHomeWidget({ id, title, placement?: "top" | "bottom", order?, blocks?, render?: (ctx) => blocks })`
  Mounts a compact widget card above or below the Home profile grid (`InstanceGridControl`). Container hides automatically when empty.
- `api.ui.addInstanceTab({ id, title, icon?, order?, blocks?, render?: (instance, ctx) => blocks })`
  Adds a custom tab to every profile editor (`EditInstanceView` left menu).
- `api.ui.addInstanceAction({ id, title, placement?: "overview" | "modsToolbar", order?, isVisible?: (instance) => boolean, run: (instance) => { ... } })`
  Adds an action button either to the `Overview` hero toolbar (`"overview"`) or `Mods` tab toolbar (`"modsToolbar"`).
- `api.ui.removeSlot(slotId)` -> removes any registered slot dynamically.

`ctx` / returned `handle` provides `{ id, update(blocks), remove() }` (in `addInstanceTab`, `ctx.instance` is also present).

#### Declarative Block Schema (`blocks` array)
All controls automatically inherit active ZenithLauncher `{DynamicResource ...Brush}` palette and `AppFontFamily`.
- `{ type: "heading", text, subtitle? }`
- `{ type: "text", text, muted?: boolean }`
- `{ type: "badge", text, tone?: "neutral" | "accent" | "danger" }`
- `{ type: "card", title?, children: Block[] }`
- `{ type: "row", spacing?: number, wrap?: boolean, children: Block[] }`
- `{ type: "list", items: [{ title, subtitle?, rightText?, onClick?: () => void }] }`
- `{ type: "input", label?, value?, placeholder?, onChange?: (newText) => void }`
- `{ type: "toggle", label, description?, value?: boolean, onChange?: (checked) => void }`
- `{ type: "select", label?, options: string[], value?, onChange?: (selected) => void }`
- `{ type: "button", text, style?: "primary" | "sub" | "danger", onClick?: () => void }`
- `{ type: "progress", label?, value: number, max?: number }`

#### Timers (`api.timers`)
All timers execute thread-safely inside the plugin's Jint lock and are **automatically cancelled and disposed** on disable, reload, or removal:
- `const id = api.timers.setTimeout(fn, ms)` (minimum 50 ms)
- `const id = api.timers.setInterval(fn, ms)` (minimum enforced `>= 500 ms`)
- `api.timers.clearTimeout(id)` / `api.timers.clearInterval(id)`

#### Network & Minecraft Server Pinger (`api.http`, `api.minecraft`)
Requires `"network"` permission:
- `api.http.get(url)` -> response string.
- `api.http.postJson(url, bodyObjOrString)` -> response string.
- `api.minecraft.pingServer(host, port?, timeoutMs?)` -> returns a **Promise** resolving to `{ success, motd, version, onlinePlayers, maxPlayers, online, max, latencyMs, error }`. Also accepts an optional callback argument `pingServer(host, port, (res) => ...)`.

#### Filesystem (`api.fs`) & Logging (`api.log`)
- `api.fs.dataDir()`, `exists(path)`, `dirExists(path)`, `readText(path)`, `writeText(path, content)`, `createDir(path)`, `copyDir(src, dst, overwrite?)`, `zipDir(src, zipPath)`, `listDir(path)`, `join(...parts)`.
- `api.log.info(msg)`, `api.log.warn(msg)`, `api.log.error(msg)`.

#### Lifecycle Hooks (`api.on*` / `api.events.*` / `api.hooks.*`)
- `onBeforeGameLaunch((ctx) => { /* ctx.instance, ctx.addJvmArg("-Dfoo=1"), ctx.cancel = true, ctx.cancelReason = "..." */ })`
- `onGameLaunched((instance) => {})`
- `onGameExited((instance, exitCode) => {})`
- `onLogReceived((line) => {})` (subscribe only if needed — skips forwarding when unused)
- `onInstanceCreated((instance) => {})`
- `onInstanceDeleted((instanceId) => {})`
- `onInstanceSelected((instanceOrNull) => {})`
- `onThemeChanged((accentHex) => {})`
- `onLanguageChanged((langCode) => {})`
- `onSettingChanged((key, newValue) => {})`
- `onSettingButton(settingKey, () => {})`

### 3.4 `.js` Pitfalls & Anti-Patterns
- **Never use DOM/Node globals:** `window`, `document`, `fetch`, `require`, `process`, global `setTimeout` do not exist. Always use `api.http.*`, `api.timers.*`, `api.ui.*`.
- **Never loop infinitely or sleep synchronously:** `while(true)` will abort at 500k statements; use `api.timers.setInterval`.
- **Keep `manifest` / `settings` literal:** Static AST probing inspects `manifest` and `settings` as object/array literals before execution; computed expressions in `manifest` won't appear before trust.

---

## 4. Managed .NET Plugins (`.dll` / C# 13 + Avalonia 12.1)

`.dll` plugins compile against `ZenithLauncher.PluginApi` (`net10.0`), load from an in-memory stream (`LoadFromStream`) into an isolated collectible `AssemblyLoadContext`, and unload cleanly without file locks.

### 4.1 Minimal `.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\\..\\PluginApi\\ZenithLauncher.PluginApi.csproj">
      <Private>false</Private>
      <ExcludeAssets>runtime</ExcludeAssets>
    </ProjectReference>
  </ItemGroup>
</Project>
```

Build command: `dotnet build MyPlugin.csproj -c Release`

### 4.2 Entry Point Contracts (`ZenithLauncher.PluginApi`)

- **`[ZenithPlugin(id, name, version, Author = "...", Description = "...")]`**: required on your entry class for zero-execution metadata discovery.
- **`IZenithPlugin : IDisposable`**:
  - `SettingsSchema` / `ProfileActions`
  - `void Initialize(IPluginHost host)`
  - Virtual async lifecycle hooks: `OnBeforeGameLaunchAsync`, `OnGameLaunchedAsync`, `OnGameExitedAsync`, `OnLogReceived`, `OnInstanceCreatedAsync`, `OnInstanceDeletedAsync`, `OnInstanceSelectedAsync`, `OnThemeChangedAsync`, `OnLanguageChangedAsync`, `OnSettingChanged`, `OnSettingButtonAsync`, `OnProfileActionAsync`, `Dispose()`.
- **`ICustomSettingsViewPlugin`**: `Control? CreateSettingsView()` — rendered inside the Settings tab of the plugin's card (alongside any declarative `SettingsSchema` items).

### 4.3 `IPluginHost` UI Slots & Host Access

```csharp
Window? win = host.GetMainWindow(); // Available to .dll plugins on UI thread; null in JS
host.OpenInstanceFolder(instanceId, "mods");
PluginServerPingResult ping = await host.PingMinecraftServerAsync("mc.example.net", 25565);

host.RegisterSidebarPage(new PluginSidebarPageDescriptor { Id = "my-page", Title = "Monitor", IconSvgData = "M...", Order = 50, Factory = BuildPage });
host.RegisterHomeWidget(new PluginHomeWidgetDescriptor { Id = "my-widget", Title = "Widget", Placement = HomeWidgetPlacement.Top, Order = 10, Factory = BuildWidget });
host.RegisterInstanceTab(new PluginInstanceTabDescriptor { Id = "my-tab", Title = "Inspector", IconSvgData = "M...", Order = 80, Factory = info => BuildTab(info) });
host.RegisterInstanceAction(new PluginInstanceActionDescriptor { Id = "my-btn", Title = "Inspect", Placement = InstanceActionPlacement.ModsToolbar, ExecuteAsync = async info => { ... } });
host.RegisterOverlayControl(new PluginOverlayDescriptor { Id = "my-hud", ZIndex = 50, IsHitTestVisible = false, Factory = BuildHud });
host.UnregisterUiSlot("my-widget");
```

Note: When registering `Overlay` controls, keep root panels transparent (`Background = null`) with explicit `HorizontalAlignment` / `VerticalAlignment` and set `IsHitTestVisible = false` unless interactive controls need clicks. All slots registered by your plugin are removed automatically on disable/reload/uninstall.

### 4.4 Theming Rules for `.dll` Avalonia Controls (Strict)

**Never hardcode hex colors (`#1E1E22`, `Colors.White`) on controls.** Always bind `DynamicResourceExtension` (`Avalonia.Markup.Xaml.MarkupExtensions`):

```csharp
ctrl[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
ctrl[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
text[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");
```

**Core Theme Tokens:**
- **Surfaces:** `BgBrush`, `SidebarBgBrush`, `SurfaceBrush`, `ContentSurfaceBrush`, `CardBrush`, `CardAltBrush`, `PanelBrush`, `FieldBrush`, `InputFocusBrush`, `ChipBrush`, `IconChipBrush`.
- **Accents:** `AccentBrush`, `AccentBrushHover`, `AccentPressed`, `OnAccentBrush`, `AccentSoftBrush`, `AccentDimBrush`, `AccentBorderBrush`.
- **Borders:** `BorderDarkBrush`, `BorderStrongBrush`, `BorderCardSoftBrush`, `BorderHoverBrush`, `BorderInputBrush`.
- **Text:** `TextPrimaryBrush`, `TextSecondaryBrush`, `TextSoftBrush`, `TextMutedBrush`, `TextCaptionBrush`, `TextDisabledBrush`.
- **Status:** `DangerBrush`, `DangerLightBrush`, `DangerBgDeepBrush`, `WarningBrush`.
- **Typography & Classes:** `AppFontFamily`; add `primaryBtn`, `subBtn`, `dangerBtn` to `Button.Classes`, `darkInput` to `TextBox.Classes`, `darkCombo` to `ComboBox.Classes`.

---

## 5. Turnkey Templates

### Template A: Live Minecraft Server Monitor (`.js` HomeWidget + SidebarPage)

```js
export const manifest = {
    id: "server-status-widget",
    name: "Server Status Widget",
    version: "1.0.0",
    author: "Zenith Community",
    description: "Pings a configured Minecraft server periodically and renders a live Home widget.",
    permissions: ["network"]
};

export const settings = [
    { key: "host", type: "string", title: "Server address", defaultValue: "mc.hypixel.net" },
    { key: "port", type: "number", title: "Port", min: 1, max: 65535, step: 1, defaultValue: 25565 }
];

export function register(api) {
    let lastStatus = "Checking server...";
    let widgetHandle = null;

    function buildBlocks() {
        const host = String(api.config.get("host", "mc.hypixel.net"));
        return [
            {
                type: "card",
                title: `Server Status — ${host}`,
                children: [
                    { type: "row", children: [
                        { type: "badge", text: lastStatus, tone: lastStatus.startsWith("Online") ? "accent" : "neutral" },
                        { type: "button", text: "Refresh", style: "sub", onClick: refresh }
                    ]}
                ]
            }
        ];
    }

    function refresh() {
        const host = String(api.config.get("host", "mc.hypixel.net"));
        const port = Number(api.config.get("port", 25565));
        api.minecraft.pingServer(host, port).then((res) => {
            lastStatus = res.success
                ? `Online: ${res.onlinePlayers}/${res.maxPlayers} (${res.latencyMs} ms)`
                : `Offline (${res.error})`;
            widgetHandle?.update(buildBlocks());
        });
    }

    widgetHandle = api.ui.addHomeWidget({
        id: "server-widget",
        title: "Server Monitor",
        placement: "top",
        order: 20,
        render: () => buildBlocks()
    });

    refresh();
    api.timers.setInterval(refresh, 30000);
    api.onSettingChanged(() => refresh());
}
```

### Template B: Profile Mod Auditor (`.js` InstanceTab + InstanceAction)

```js
export const manifest = {
    id: "mod-auditor-tab",
    name: "Mod Auditor",
    version: "1.0.0",
    author: "Zenith Community",
    description: "Adds an Inspector tab and a Mods toolbar action inside profile settings.",
    permissions: ["fs.instances"]
};

export function register(api) {
    api.ui.addInstanceTab({
        id: "mod-inspector",
        title: "Inspector",
        order: 90,
        render: (instance) => {
            const modsDir = api.fs.join(instance.path, "mods");
            const files = api.fs.dirExists(modsDir) ? api.fs.listDir(modsDir) : [];
            return [
                { type: "heading", text: instance.name, subtitle: `${instance.version} · ${instance.loaderType}` },
                { type: "badge", text: `${files.length} files in mods/`, tone: "accent" },
                { type: "button", text: "Open mods folder", style: "sub", onClick: () => api.instances.openFolder(instance.id, "mods") },
                { type: "list", items: files.slice(0, 20).map((f) => ({ title: f })) }
            ];
        }
    });

    api.ui.addInstanceAction({
        id: "open-config-btn",
        title: "Config Folder",
        placement: "overview",
        run: (instance) => api.instances.openFolder(instance.id, "config")
    });
}
```

### Template C: Managed Avalonia Sidebar + HUD Overlay (`.dll` C#)

```csharp
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using ZenithLauncher.PluginApi;

namespace SampleUiPlugin;

[ZenithPlugin("sample-ui-dll", "Custom Dashboard (.NET)", "1.0.0", Author = "Author", Description = "Adds custom sidebar page and HUD overlay.")]
public sealed class SampleUiPlugin : IZenithPlugin
{
    private IPluginHost? _host;

    public void Initialize(IPluginHost host)
    {
        _host = host;

        host.RegisterSidebarPage(new PluginSidebarPageDescriptor
        {
            Id = "custom-dash",
            Title = "Dashboard",
            Order = 40,
            Factory = BuildSidebarView
        });

        host.RegisterOverlayControl(new PluginOverlayDescriptor
        {
            Id = "mini-corner-badge",
            IsHitTestVisible = false,
            ZIndex = 10,
            Factory = BuildCornerBadge
        });
    }

    private Control BuildSidebarView()
    {
        var title = new TextBlock { Text = "Custom Managed Page", FontSize = 18, FontWeight = FontWeight.Bold };
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
        title[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");

        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            Child = title
        };
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
        return card;
    }

    private Control BuildCornerBadge()
    {
        var txt = new TextBlock { Text = $"Profiles: {_host?.GetInstances().Count ?? 0}", FontSize = 11 };
        txt[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("AccentBrush");
        txt[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");

        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 48, 20, 0),
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = txt
        };
        badge[!Border.BackgroundProperty] = new DynamicResourceExtension("CardAltBrush");
        badge[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
        return badge;
    }

    public void Dispose() => _host = null;
}
```
