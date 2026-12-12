# Zenith Launcher — Architecture Map

Compact architectural index for `ZenithLauncher` (C# / .NET 10 / Avalonia 12 / `CommunityToolkit.Mvvm`). Update this document in the same commit whenever modules, services, entry points, or data flows change.

---

## 1. Project Layout & Entry Points

- **Git repository root**: `ZenithLauncher/` (`git -C ZenithLauncher ...`). Tests reside alongside at `../ZenithLauncher.Tests/`.
- **Projects**:
  - `ZenithLauncher/ZenithLauncher.csproj` (`net10.0-windows`, `WinExe`, `InternalsVisibleTo="ZenithLauncher.Tests"`).
  - `ZenithLauncher/PluginApi/ZenithLauncher.PluginApi.csproj` — public plugin SDK (`PluginContracts.cs`, `PluginContractsV2.cs`, `PluginContractsV2.CatalogAndJava.cs`).
  - `ZenithLauncher/Plugins/SaveGuard/Zenith.SaveGuard.csproj` — bundled managed `.dll` plugin staged via MSBuild target `StageBundledDotNetPlugins` into `BundledPlugins/save-guard/`.
  - `ZenithLauncher.Tests/ZenithLauncher.Tests.csproj` — xUnit v3 + `Avalonia.Headless.XUnit` (`TestAppBuilder.cs`, `TempAppDataScope`).
- **Startup pipeline**:
  1. `Program.Main` (`Program.cs`) — sets AppUserModelID, handles `--rpc-selftest`, enforces single-instance mutex + Named Pipe IPC (`ZenithLauncher_SingleInstance_IPC`), initializes `StartupHardwareAcceleration` from config, and starts Avalonia (`App`).
  2. `App.Initialize` & `App.OnFrameworkInitializationCompleted` (`App.axaml.cs`) — attaches crash handlers, loads XAML/resources, instantiates `MainWindowViewModel`, handles headless `--launch <idOrName>` shortcut mode (`OnExplicitShutdown`), otherwise creates `MainWindow`, `TrayIcon`, and the single-instance pipe listener.
  3. **Composition Root**: `MainWindowViewModel` (`ViewModels/Shell/MainWindowViewModel.cs` + `Config`/`Updates`/`Plugins`/`DialogsAndBindings`) constructs core services (`AccountService`, `InstanceService`, `LaunchService`, `ModLoaderService`, `PluginManager`, `PluginHostBridge`) and child ViewModels (`AccountsVm`, `Launch`, `InstancesManager`, `ThemeSettingsVm`, `LauncherSettingsVm`, `Navigation`, `Console`).

---

## 2. Paths & Persistent Storage (`Services/ZenithPaths.cs`)

All user state lives under `%AppData%\.zenith` (overridable via `ZenithPaths.AppDataDirOverride` or `ZENITH_APPDATA_DIR`):

- `launcher_config.json` — `LauncherConfigData` (RAM, Java slots, theme/accent, particles, motion, language, scale, hardware acceleration).
- `instances.json` + `instances/<name>/` (or `families/`, `shared_game/`) — profiles managed by `InstanceService`.
- `accounts.json` — DPAPI-protected accounts (`AccountService`, `MicrosoftAuthService`, `ElyAuthService`).
- `plugins/` + `plugins_state.json` — user `.js` and `.dll` plugins, per-plugin `<id>/config.json`, and synced `PLUGINS_AI_GUIDE.md`.
- `servers/` — managed dedicated servers (`ServerCreatorService`).
- `launcher.log` (+ `.old`), `crash.log`, `weather_accumulation.json`, `versions_cache.json`.

---

## 3. Subsystems Map

| Subsystem | Folder(s) | Key Services / Core | ViewModels | Views / Controls |
| --- | --- | --- | --- | --- |
| **Shell & Navigation** | `ViewModels/Shell/`, `ViewModels/Dialogs/`, `ViewModels/Components/`, `Views/`, `Views/Dialogs/`, `Services/` | `AccountService`, `MicrosoftAuthService`, `ElyAuthService`, `DiscordPresenceService`, `GitHubUpdateService`, `LauncherLog`, `AtomicFileWriter` | `MainWindowViewModel` (`+ Config`/`Updates`/`Plugins`/`DialogsAndBindings`), `PluginModalCoordinator`, `NavigationViewModel` (`+ History`/`Breadcrumbs`), `ConsoleViewModel` | `MainWindow` (routes static & `SyncPane` screens through `PluginVisualPatchService`), `SidebarNavigationControl`, `BottomLaunchBarControl`, `GameConsoleDrawerControl`, `ModalsHostControl` (`JavaAndConfirmModalsControl`, `PluginModalsControl`, `ImportProfileModalControl`, `AddToInstanceModalControl`), `UpdateNotificationView` |
| **Launch** | `Services/Launch/`, `Services/`, `ViewModels/Components/`, `Views/` | `LaunchService` (`+ Arguments`, `ILaunchService`), `JavaRuntimeService` (`+ Adoptium`), `ModLoaderInstaller`, `NativesExtractor`, `LaunchLogWriter`, `ModLoaderService`, `JavaVersionHelper`, `JvmArgsValidator` | `LaunchViewModel` | `BottomLaunchBarControl`, `JavaInstallerWindow` |
| **Instances** | `Services/`, `Services/Instances/`, `ViewModels/`, `ViewModels/Instances/`, `Views/`, `Views/Instances/` | `InstanceService` (`IInstanceService`, `FileSystemWatcher`), `InstanceImportService` (MultiMC/Modrinth/CurseForge/Generic), `InstanceShortcutService`, `InstanceExportService`, `ModConflictAudit`, `ModCompatibilityAuditService`, `ModVersionConstraintEvaluator`, `ModMetaReader`, `IconGalleryService` | `InstancesViewModel`, `EditInstanceViewModel` (`SyncExternalInstanceChanges`, dynamic `HasModsSupport`/`HasShaderSupport`), `CreateProfileViewModel`, `FileListViewModel` (domain partials), `CloneProfileViewModel`, `IconPickerViewModel` | `ProfilesView`, `InstanceGridControl`, `EditInstanceView` (`InstanceOverviewTab`, `InstanceLogsTab`, `InstanceDataPacksTab`, `InstanceWorldsTab`, `InstanceServersTab`, `InstanceSettingsTab`, `InstanceOverlaysControl`), `CreateProfileView`, `FileListView`, `IconPickerWindow` |
| **Catalog** | `Services/`, `Services/Catalog/`, `Models/Catalog/`, `ViewModels/`, `ViewModels/Catalog/`, `Views/`, `Views/Catalog/`, `Controls/Markdown/`, `Common/Utils/` | `ModrinthApiService`, `CurseForgeApiService`, `CatalogMergeHelper`, `CatalogDownloadHelper`, `CatalogProjectDetailsHelper`, `ModpackInstallerService`, `InstanceContentService`, `ContentInstalledRegistry`, `ContentMetadataReader`, `CatalogFirstPageCache`, `ResilientDownloadService`, `MarkdownBlockParser` (`+ Inline`, `MarkdownBlockTypes`), `WebFallback`; models in `Models/Catalog/` (`ModrinthFullProject`, `ModrinthGalleryModels`, `ModrinthVersionModels`, `ModrinthSearchModels`) | `ViewModels/Catalog/` (`ModpacksBrowserViewModel` + `SearchAndFilters`/`Details`/`AddToInstance`/`Install`/`InstalledAndDelete`, `ContentBrowserViewModel` + `SearchAndFilters`/`Details`/`InstallAndDelete`, `BrowserTag`), `AuthorProfileViewModel`, `ModrinthProjectItemViewModel`, filter VMs | `ModpacksView`, `ContentBrowserView`, `ProjectDetailsView`, `Views/Catalog/` (`ProjectHeaderControl`, `ProjectDetailTabsBar`, `ProjectDescriptionTab`, `ProjectGalleryTab`, `ProjectVersionsFilterBar`, `ProjectChangelogTab`, `ProjectVersionsTab`, `ProjectVersionDetailControl`, `CatalogViewHelper`), `Controls/Markdown/` (`MarkdownBlocksControl`, `MarkdownParagraphControl`, `MarkdownBlock`, `MarkdownSocialButton`, `MarkdownImageHelper`), `AuthorProfileView`, `CatalogSkeletonList`, filter dropdowns |
| **Servers** | `Services/Servers/`, `Services/`, `ViewModels/Servers/`, `ViewModels/`, `Views/Servers/`, `Views/` | `ServerCreatorService` (`ServerSoftwareCatalog`, `ServerInstallers`, `ServerConfigAndFilesService`), `ServersDatService`, `MinecraftServerPinger`, `ServerPropertiesRules` | `CreateServerViewModel` (`+ Creation`/`RuntimeAndConsole`/`PropertiesPluginsAndPlayers`/`Files`/`World`, `ServerItemEntry`), `ServerManagerViewModel` | `CreateServerView`, `Views/Servers/` (`ServerCreateFormControl`, `ServerOverviewTab`, `ServerConsoleTab`, `ServerPropertiesTab`, `ServerWorldTab`, `ServerFilesTab`, `ServerPluginsTab`, `ServerPlayersTab`, `ServerSettingsTab`), `ServerManagerView` |
| **Settings & Theming** | `UI/Theming/`, `Themes/`, `Services/Localization/`, `ViewModels/Settings/`, `ViewModels/Pages/`, `Views/`, `Views/Settings/` | `ZenithTheme`, `L10n` (`LocaleEn/Ru/De/Fr/Tr/Uk`), `TrExtension` | `LauncherSettingsViewModel` (`+ Game`/`Java`/`System`/`Appearance`/`Particles`/`Plugins`, `ThemeCardModels`), `ThemeSettingsViewModel`, `AccountsViewModel` | `LauncherSettingsView`, `Views/Settings/` (`SettingsGameTab`, `SettingsJavaTab`, `SettingsSystemTab`, `SettingsAppearanceTab`, `SettingsThemeCard`, `SettingsParticlesCard`, `SettingsPluginsTab`), `ThemeSettingsView`, `AccountsView`, `Brushes.axaml`, `Buttons.axaml` (`Base`/`Catalog`/`Navigation`), `Inputs.axaml` |
| **Particles & Motion** | `Controls/`, `Controls/Particles/`, `UI/Animations/`, `Services/` | `MinecraftParticleSpriteCache`, `ZenithMotion` (`+ Properties`/`Core`/`ModalsAndPanels`/`PopupsAndExpanders`), `UiFx`, `SmoothScrollBehavior` | Bound via `LauncherSettingsViewModel` | `Controls/Particles/` (`ParticleOverlayControl`, `SharedPhysicsBridge`, `DriftSurface`, `ParticleVisualHandler` + `Simulation`/`DriftsAndCursor`/`DriftPhysics`/`Rendering`/`Persistence`), `SnowCollider`, `ColorPadControl`, `RamCardControl` |
| **Plugins** | `Services/Plugins/`, `Services/Plugins/Ui/`, `Services/Plugins/Js/`, `ViewModels/Dialogs/`, `PluginApi/`, `BundledPlugins/`, `Plugins/SaveGuard/` | `PluginManager` (`+ Bundled`/`Discovery`/`Hooks`/`Install`/`Watcher`), `PluginServiceRegistry` (`PluginScopedServiceProvider`), `PluginLifecycleScope`, `JsPluginRuntime` (`JsPluginInstance`, `JsAstMetadataExtractor`, `JsApiBuilder`, `JsFsAndHttpApi`, `JsProfilesAndLaunchApi`, `JsCatalogAndJavaApi`, `JsUiAndEventsApi`, `JsTimersAndPingApi`, `JsThemeApi`, `JsModalApi`), `DotNetPluginRuntime`, `PluginHostBridge` (`+ InstanceOperations`/`CatalogOperations`/`FsOperations`/`HttpOperations`, `PluginScopedHost`), `CatalogModResolverService` (`+ Resolution`, `ICatalogHttpClient`, `CatalogProviderHttpQueries` `+ CurseForge`), `JavaInventoryService`, `PluginManifestModels`/`PluginStateModels`, `PluginUiSlotRegistry`, `PluginThemeAndStyleService`, `PluginVisualPatchService` (`+ Handles`), `PluginUiBlockModels`/`PluginDeclarativeSurface`/`PluginDeclarativeBlockRenderers` (`+ InputAndLayoutRenderers`)/`PluginDeclarativeReconciler` (strict theme-token cards/tones without hardcoded warning/danger colors and `TextBlock` button labels preserving `_`); bundled reactive `crash-doctor.js` (v2.1.0 live `onLogReceived` + exit-0/non-zero modal with inline error panels & tiered dependency resolution), `launch-guard.js`, `modpack-pulse.js`, `SaveGuardPlugin` (`+ SnapshotService`/`UiBuilder`/`Localization`) | `PluginModalCoordinator` (`PluginModalFooterButton`), `PluginEntryViewModel`, `PluginSidebarPageItem`, `PluginHomeWidgetItem`, `PluginOverlayItem`, `PluginTrustRequest` | `LauncherSettingsView` (Plugins tab), `PluginModalsControl` (`CardBrush` v2 modal + Trust & Details modals in `ModalsHostControl` with `Success`/`Error`/`Warning` toasts), `MainWindow` screen mount/patch pipeline (`SidebarHost`, `ProfilesPane`, `BottomBarHost`, `SyncPane`, `PluginPagePane`, `PluginOverlayHost`), `EditInstanceView` |

---

## 4. Core Data Flows

1. **Game Launch**:
   `BottomLaunchBarControl` -> `LaunchViewModel.LaunchGameAsync` -> `PluginManager.InvokeBeforeGameLaunchAsync` (extra JVM/game args, env vars, or cancel) -> `LaunchService.LaunchAsync` (Java resolution/Adoptium download, ModLoader install via CmlLib/meta APIs, natives extraction, process spawn) -> `ConsoleViewModel` / `PluginManager.InvokeLogReceived` -> exit -> `PluginManager.InvokeGameExitedAsync`.
2. **Catalog Browse & Install**:
   `ModpacksView` / `ContentBrowserView` -> `ModpacksBrowserViewModel` / `ContentBrowserViewModel` -> `ModrinthApiService` + `CurseForgeApiService` (merged/deduped) -> `ResilientDownloadService` -> `InstanceService` / `Modpack` archive extraction -> `InstancesViewModel` refresh.
3. **Config & Live Theming**:
   UI setting change -> `LauncherSettingsViewModel` / `ThemeSettingsViewModel` -> `ZenithTheme.Apply` updates `Application.Resources` `{DynamicResource}` brushes + raises `ThemeApplied` (handled by `PluginThemeAndStyleService` to preserve active plugin overrides over refreshed host baselines) -> `MainWindowViewModel.SaveLauncherConfig` (debounced background flush via `AtomicFileWriter` to `launcher_config.json`).
4. **Plugin Lifecycle & Sandboxing**:
   `PluginManager.Initialize` syncs `PLUGINS_AI_GUIDE.md` (SHA-256), seeds/upgrades bundled plugins (`SeedBundledPlugins` upgrades higher versions without resurrecting user-deleted IDs and re-prompts trust via `PromptUpgradedBundledPluginsAsync`), and runs `ReloadPlugins()` -> `DiscoverPluginFiles` (`plugins/` + 1-level `<id>/*.dll`) -> passive metadata probe (`JsPluginRuntime` AST / `DotNetPluginRuntime` PE metadata, zero code execution before trust) -> user trust confirmation (`TrustConfirmationHandler`) -> create `PluginLifecycleScope` + `PluginScopedHost` (`IPluginModalService`, `IPluginThemeService`, `IPluginUiPatchService`, `IPluginCatalogService`, `IPluginJavaService`, `IPluginModAuditService`, and full-trust `IServiceProvider` host services) -> load into Jint / collectible ALC -> register hooks, UI slots, modals, themes, Styles, and screen/visual patches. Disable/unload runs deterministic `PluginLifecycleScope.ExecuteRollback` (cancel `LifetimeToken` -> close modals -> revert visual patches & interceptors -> revert styles/dictionaries/brushes -> clear slots & Discord override -> LIFO cleanup) prior to `Dispose()` and collectible ALC unload.
5. **Mod Audit & Catalog Resolution**:
   `ModCompatibilityAuditService` + `ModMetaReader` + `ModVersionConstraintEvaluator` evaluate `.jar` metadata (`fabric.mod.json`, `quilt.mod.json`, `mods.toml`, `neoforge.mods.toml`, `mcmod.info`, bytecode major) to isolate single broken mods from whole-pack version/loader mismatches. `CatalogModResolverService` resolves `.jar` hashes/projects (Modrinth batch + CurseForge fallback) and installs replacements atomically after moving the superseded `.jar` into `<instance>/.zenith_backups/mods/` outside `mods/`.

---

## 5. Build, Test & Installer Commands

- **Run in dev**: `.\run-dev.ps1` (from `ZenithMGT/` or `ZenithLauncher/`)
- **Debug build**: `dotnet build ZenithLauncher\ZenithLauncher.csproj -c Debug`
- **Release build**: `dotnet build ZenithLauncher\ZenithLauncher.csproj -c Release`
- **Test suite**: `dotnet test ZenithLauncher.Tests\ZenithLauncher.Tests.csproj`
- **Release installer (Inno Setup 6)**: `powershell -ExecutionPolicy Bypass -File ZenithLauncher\installer\Build-Installer.ps1` -> `ZenithLauncher\Output\ZenithLauncher_Setup_v<Version>.exe`
