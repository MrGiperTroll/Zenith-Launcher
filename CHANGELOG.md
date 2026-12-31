# Changelog

All notable changes to Zenith Launcher will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.8.8] - 2026-12-31

### Interface and motion

- Slide real pages when switching sections, including catalog categories and settings tabs. The selection indicator follows the selected tab and handles rapid reversals.
- Choose a restrained, balanced, expressive or reduced-motion preset in Appearance. Adjust navigation and catalog speed and inertia separately, plus feedback and smooth scrolling speed. Opening dropdowns and other secondary effects have independent switches.
- Use the same themed selectors for motion presets and other launcher settings. Keep controls accessible when effects are disabled, and respect Windows reduced motion.
- Give Forge and Vanilla icons transparent backgrounds, use an orange variant of the anvil in the catalog for CurseForge, and give Ely.by an original pixel-letter mark.
- Keep the account switcher footer fixed when account counts change, disable unavailable account actions without hiding them, and center the empty-profile prompt. Align the motion settings disclosure arrow with its master switch.

### Snow and weather

- Optionally let some snowflakes pass through surfaces so snow settles on lower objects as well as the top layer.
- Fix snow accumulation rendering during page transitions and keep snow aligned with the moving pages.
- Render rear weather particles behind card edges and foreground particles in front without hiding their entire sprite. Keep snow, autumn leaves and sakura accumulation bounded by the selected height and surface width.

### Catalog and responsiveness

- Reuse matching catalog results only when their query and content still match. Release retired pages, gallery images and obsolete requests rather than retaining them.
- Prepare version filters away from the interface thread, avoid unnecessary repeated storage work and preserve transfer status when returning to the catalog.
- Distinguish loading a project thumbnail from a missing or invalid image, and retain the actual thumbnail once decoded.
- Fix Ely.by sign-in via the OAuth relay by rejecting provider redirects explicitly without forwarding credentials.

## [1.8.7] - 2026-12-30

### First launch

- Choose a theme, data folder, language and bundled plugins on a new profile. Preview colors immediately or skip setup to use the recommendations. The Discord switch follows the installer choice.
- Start with the violet Zenith palette and Material You enabled. Existing profiles keep their settings and skip setup.

### Startup animation

- Watch the Zenith logo settle into the title bar before setup opens. Turn the animation off independently in settings. It also respects the global animation switch and Windows reduced motion.

## [1.8.6] - 2026-12-30

### Launcher updates

- Prepare one-click updates for installed launchers that contain the project public key. Updates are accepted only after checking an authenticated release manifest, the exact version and installer digest, or the existing Windows publisher verification.
- Preserve the verified manual update path for older versions and portable copies. Windows executable signing is not part of this release.
- Keep the installer's read-only file lease from final checksum verification through process launch.

## [1.8.5] - 2026-12-30

### Interface and maintenance

- Replace four compatibility images with original pixel-art markers for MultiMC, Forge, OptiFine and Vanilla. Their names and behavior are unchanged.
- Bundle the unmodified upstream Monocraft Regular 4.2 font and update artwork credits.

## [1.8.4] - 2026-12-30

### Downloads, accounts and plugins

- Bound account, catalog and update metadata requests in size and time. Keep OAuth error messages limited and do not cache token responses in the Worker.
- Apply JVM argument permissions consistently and settle cancelled plugin dialogs.
- Limit plugin HTTP request duration, redirect handling and download stalls, preserving existing files on failure.
- Write update-helper diagnostics to the selected launcher data directory.

### Interface and maintenance

- Make theme-save cancellation and scheduling more dependable, and route clipboard commands through a testable desktop service.
- Crash Doctor now runs locally only. Remove AI settings, cloud requests and built-in AI analysis; retain local crash diagnostics. The retired cloud routes are also removed from the Worker source but require a separate deployment.
- Clarify privacy, release verification, plugin trust and signing requirements. Signing enrollment is still pending.

Worker changes require a separate deployment.


## [1.8.3] - 2026-12-30

### Catalog and profiles

- Preserve the selected catalog version when adding datapacks to a world, even when the version is outside the initial list.
- Keep selected game versions and loader filters consistent when opening details or installing a modpack. Avoid falling back to an incompatible download or silently changing catalog source.
- Reject Modrinth manifests with missing game versions or conflicting loaders instead of guessing.
- Keep profile settings when cloning, without reusing the source profile's runtime identity. Ignore stale version and loader responses and prevent launch without a selected profile.

### Interface and files

- Prevent toggling a file from overwriting another file with the target name.
- Reject ambiguous or invalid world archives; accept a single world inside wrapper directories.
- Search by display title or filename and match translated settings labels without hiding their parent sections.
- Cancel superseded author requests and limit thumbnail loading to avoid stale cards.

### Development

- Consolidate catalog card mapping and keep author service data independent of view models.
- Update the project rules and verification guide to identify the actual test entry points and supported signing policy.

## [1.8.2] - 2026-12-30

### Files, accounts and launching

- Preserve folders when a plugin move fails and protect account and configuration backups.
- Open file locations without executing the selected mod. Preserve valid JVM module options on Java 9–11.
- Return account snapshots rather than sharing mutable account state during refresh.
- Require official Fabric and Quilt profile metadata; OptiFine mirror downloads require approval of the exact version and fingerprint.

### Downloads and updates

- Prevent catalog files with conflicting owners from overwriting each other. Recover when registering a downloaded file fails.
- Resume downloads only for the same final resource and strong validator; improve transfer estimates and time out stalled response bodies.
- Keep portable updates manual. Automatic installer execution requires a trusted matching signed publisher; unsigned installations must update manually.

### Verification

- Document reproducible test commands and CI evidence. Add Worker quota, route and upstream error tests. Worker changes require a separate deployment.

## [1.8.1] - 2026-12-30

### Modpacks and profiles

- Recover interrupted modpack updates when Zenith starts again, rather than leaving a partially updated profile.
- Keep manually installed mods and configuration files from being silently replaced by conflicting pack files. Reject unreadable pack tracking data before an update.
- Compare prerelease versions correctly and report catalog failures instead of incorrectly saying a pack is current.
- Validate installed dependencies before reporting successful updates, and clean up failed world downloads.
- Reject imports with an unknown Minecraft version rather than assigning a guessed version. Keep profile operations coordinated while cloning.

### Launching and repairs

- Reuse prepared Fabric profiles when the version service cannot be reached, including server errors.
- Check local Ely.by launch requirements during offline preparation.
- Detect and repair damaged native libraries and archives, even when their directory metadata still looks valid.
- Stop a pending launch if its selected account was removed. Keep Discord activity tied to a running game when another game exits.
- Retry log writes and recover profile metadata after temporary file locks.

### Catalog, plugins and interface

- Keep catalog filters and sorting consistent as results arrive. Distinguish incomplete results from a successful search.
- Isolate inaccessible plugin files during discovery and allow pending managed plugin callbacks to finish before unloading.
- Crash Doctor now includes Spanish, Polish and Brazilian Portuguese messages, handles literal characters in mod names and includes fixes to bundled plugin handling.
- Use the keyboard to expand settings and open screenshots.


## [1.8.0] - 2026-12-29

### Privacy

- New installations keep Discord activity sharing off unless you opt in. Upgrades keep your saved choice. The Windows installer now displays a privacy notice.

### Downloads and offline play

- After an interrupted Modrinth or CurseForge pack download, reopen the pack and select **Continue**. Zenith can reuse partial downloads after a restart when the server confirms the file is unchanged.
- Use **Launch Game** without a connection after preparing the profile online. Zenith checks local game files, libraries, assets, Java and the loader.
- Check and repair a profile without replacing worlds or settings. Zenith backs up damaged mods before replacing files it can verify.

### Profiles and plugins

- World imports appear in the saves list once copying finishes. Large pack archives now unpack in the background.
- Stopping the game from Zenith no longer triggers a crash diagnosis.
- Unchanged bundled plugins keep their approval across launcher updates. Crash Doctor 2.7.1 contains new code and may ask for approval once.

## [1.7.7] - 2026-12-28

### Fixed

- Fixed a launch crash on Minecraft 1.13–1.16.5 (`UnsatisfiedLinkError: Failed to locate library: glfw.dll`) where native library cleanup mistakenly removed LWJGL 3 binaries on Java 8 versions. Existing affected profiles re-extract the missing DLLs automatically on next launch.

## [1.7.6] - 2026-12-28

### Fixed

- Updated the author metadata of the bundled **Background Particles** and **Crash Doctor** plugins to **MrGiperTroll**.

## [1.7.5] - 2026-12-28

### Fixed

- If a download stops, Zenith retries it and can resume when the server supports it. Existing game files stay in place until the replacement passes its checks.
- Older versions can recover missing resource copies and damaged libraries. Zenith also avoids downloading a second Java runtime during installation.
- Offline profiles for Minecraft 1.16.4 and 1.16.5 can use a compatible Mojang library to restore the Multiplayer button. Servers that require an authenticated account still require one.
- The server list now requests player counts using the 1.16.4 and 1.16.5 protocol for those profiles and keeps the address you entered when a server redirects through DNS.
- Offline reports now highlight the likely cause before routine messages. Crash Doctor distinguishes Java heap errors from native memory failures and recognizes full disks, broken archives and missing native libraries.
- Crash Doctor ignores stale logs from earlier sessions and keeps full version numbers when suggesting missing Fabric dependencies.
- If Windows blocks a bundled plugin update, the launcher can still open and retry the update on the next start.
- Simultaneous imports of worlds with the same name get separate folders. Zenith checks for level.dat before adding a world and preserves existing files if extracting a replacement fails.
- The profile editor retries unsaved changes on the next save after a temporary file lock. Plugins receive save notifications only after the launcher writes the settings.
- Screenshot previews are ready when the gallery displays the new entries.

## [1.7.4] - 2026-12-27

### Fixed

- **Modpack installed status by game version**: Filtering the catalog by a Minecraft version (for example `1.21.3`) no longer shows a modpack as **Installed** when it is only installed for a different version. Removing a modpack from a filtered catalog also targets the matching game version instead of another copy.
- **Installing with multiple versions selected**: When two or more Minecraft versions are selected in the catalog filter, clicking **Install** on a modpack opens its **Versions** tab pre-filtered to those versions so you can choose the exact build instead of guessing one automatically. The card only shows **Installed** once every selected version is installed.
- **Pre-selected versions in project details**: Opening a modpack or project from the global catalog now carries over the selected Minecraft version filter into the **Versions** tab.

## [1.7.3] - 2026-12-27

### Fixed

- **Older Forge profiles (1.8.9, 1.7.10, 1.9, 1.7.2)**: Fixed the `Could not fetch an official installer checksum.` error when launching older Forge versions whose installer files include a game-version suffix on Forge's servers, and reused already installed legacy Forge profiles on subsequent launches.
- **Modpack version filter on install**: Clicking **Install** on a modpack card in the catalog now downloads a build matching the Minecraft version selected in the filter (for example `1.8.9`) instead of always grabbing the newest version overall.
- **Versions table header hover**: Removed the border and background box that appeared around column headers such as **Version** when hovering, clicking, or focusing them inside a project's **Versions** tab.

## [1.7.2] - 2026-12-27

### Fixed

- **Account switcher layout**: Sized the quick account switcher menu tightly to its content, kept each account's type (`Microsoft`, `Ely.by`, `Offline`) aligned right next to the username, and reserved fixed space for the active checkmark so rows no longer shift when switching accounts.
- **README badges**: Replaced external `shields.io` badges in `README.md` with local SVG badges so they always load on GitHub.

## [1.7.1] - 2026-12-27

### Added

- **Account type in switcher**: Each entry in the quick account switcher menu now shows whether it is a `Microsoft`, `Ely.by`, or `Offline` account right next to the username.

### Fixed

- **Account checkmark on hover**: Fixed the active account checkmark blending into its circle when hovering over a profile in the account switcher menu.

## [1.7.0] - 2026-12-27

### Added

- **New full translations**: Added Spanish (`Español`), Brazilian Portuguese (`Português (Brasil)`), Polish (`Polski`), and Klingon (`tlhIngan Hol`), bringing full translations to 10 languages.
- **Additional languages window**: Added an **Add** (`+`) button next to the language selector in **Settings → Appearance**. Browse, search, download, use, or remove any language (including standard languages and extra community/exotic packs such as Italian, Czech, Kazakh, Belarusian, Chinese, Japanese, Korean, Pirate Speak, LOLCAT, Esperanto, Latin, Runic, and Klingon pIqaD). Missing lines in partial packs fall back to English.
- **Built-in Klingon pIqaD font & automatic font switching**: Bundled the open-source `pIqaD qolqoS` font (SIL OFL) so Klingon pIqaD renders out of the box without installing extra fonts, added a clickable font picker right inside the languages window, and automatically switch to a compatible font when a chosen language needs one.
- **Live translation editor mode (opt-in)**: Starting the launcher with `--edit-l10n` lets translators double-click UI labels to edit text live and save overrides to `translations_<lang>.txt`.

### Fixed

- **No more square placeholder glyphs across fonts**: Added a fallback font chain across all built-in and custom font styles so rare scripts (Klingon pIqaD, Runic, CJK, Korean, Thai, Hindi) display properly instead of empty squares.
- **Translation polish across all 10 full languages**: Reviewed and corrected phrasing, grammar, terminology, quotes, and tone across Russian, Ukrainian, German, French, Turkish, Spanish, Brazilian Portuguese, Polish, and Klingon.
- **Stable language list order**: Downloading, activating, removing, or auto-switching fonts no longer jumps languages around in the list.

## [1.6.10] - 2026-12-27

### Fixed

- **Ely.by and Offline skins & avatars**: Fixed Ely.by skin loading failing when Ely.by returns plain `http://` image links or redirects, kept separate cached avatars for Microsoft, Ely.by, and Offline accounts with the same username, dropped corrupted cached avatars automatically, added a backup skin and avatar source when `mc-heads.net` is unavailable, and showed an error message in the skin viewer instead of leaving the preview blank when loading fails. Importing a skin by username on an Ely.by account now checks Ely.by first.
- **Ely.by in-game skins on newer Minecraft versions**: Automatically updates `authlib-injector` to a current Java 25-compatible build (1.2.8+) when launching Ely.by accounts, with a safe fallback to the existing file if you are offline or another game window is using it.
- **Custom theme Apply button hover**: Fixed the **Apply** button in the custom theme color picker turning transparent when hovered over.

## [1.6.9] - 2026-12-26

### Fixed

- **OptiFine mirror dialog styling**: Switched the dialog heading from yellow warning text to the standard theme heading color and fixed vertical clipping on the **Cancel** button.

## [1.6.8] - 2026-12-26

### Added

- **One-time OptiFine mirror confirmation**: Before installing an uncached OptiFine build from the third-party BMCLAPI mirror (which does not provide an official SHA-256 checksum), Zenith Launcher now shows a clear one-time confirmation dialog and remembers your choice.
- **SRV & legacy Minecraft server ping**: Server status checks now resolve `_minecraft._tcp` DNS SRV records on Windows when no port is specified and fall back to the legacy `0xFE 0x01` ping protocol for Minecraft 1.6 and older servers.

### Fixed

- **Safer synchronous HTTP calls in JS plugins**: Synchronous `api.http.get` / `postJson` calls now keep the script engine lock held until completion so concurrent events cannot mutate the same script engine mid-call.

## [1.6.7] - 2026-12-26

### Fixed

- **Launching modded versions & Java handling**: Fixed profiles on Fabric, Quilt, Forge, NeoForge, and OptiFine pulling native libraries from the wrong Minecraft version instead of the parent version, blocked 32-bit native DLLs, and kept custom garbage collector flags (such as ZGC) from conflicting with default G1GC flags. Fixed Java 8 launch flags, validated Java paths and major versions across all slots, fixed selecting specific OptiFine builds and legacy OptiFine launch arguments, fixed NeoForge version matching for 1.20 and 26.x.y releases, and redacted more token formats from game logs.
- **Catalog, mod downloads & compatibility checks**: Fixed installing Modrinth content via **Add to Instance** when filters were reversed, stopped datapacks from being placed in `saves/datapacks/` without a chosen world, kept the originally selected profile when switching profiles during a download, preserved file checksums across manual version picks and modpack updates, backed up older tracked mod filenames when dependencies update under a new name, and fixed reading disabled mods, Forge/NeoForge `mods.toml` metadata, and mod conflict ranges.
- **Worlds, servers, imports & logs**: Used Minecraft's Modified UTF-8 format when reading and writing `servers.dat` and `level.dat` (keeping emoji, `§` color codes, and prompt-for-server-resource-pack state intact), kept renamed profile IDs and modpack info when folders are renamed outside the launcher, tightened icon and manifest size checks on import, fixed duplicate log lines and source switching in the instance log viewer, and improved migration, staging, and Prism export behavior.
- **Accounts, updates, Discord & UI**: Skipped broken encrypted tokens instead of sending unreadable data during background refresh, encrypted saved CurseForge API keys with Windows DPAPI, made Discord Rich Presence reconnect properly after Discord closes or restarts, aligned launcher update URL checks, fixed Reset buttons in profile settings, stopped duplicate capes in the skin manager, fixed gallery animation frames after unloading, and improved profile drag handling and navigation.
- **Plugin permissions, Crash Doctor & proxy hardening**: Blocked `fs.full` plugins from touching `launcher_config.json`, `data_root.txt`, and state backups, closed launch-flag and local-network bypasses across plugins, downloads, imports, and server pings, fixed a memory leak when unloading the background particles plugin, sent the actual launched Java version and UTF-8 JSON to optional AI Crash Doctor checks (without reusing old crash reports), and added request rate limits, body size caps, and redirect validation to the Cloudflare Worker proxy.

## [1.6.6] - 2026-12-26

### Fixed

- **Windows x64 native library extraction**: Filtered out `arm64`/`aarch64`/`x86`/`win32`/`i686` native JARs so non-x64 binaries can never block x64 DLLs, and cleared stale DLLs from the profile `natives` folder whenever the target Minecraft version changes.
- **NeoForge on Minecraft 1.20.1**: Removed the dead `20.1.63` fallback and switched 1.20.1 NeoForge discovery and installation to the real `net/neoforged/forge` builds (`1.20.1-47.1.x`) with official checksum verification.
- **Legacy Forge installation (1.7.10, 1.8.9, early 1.12.2)**: Installed older Forge installers directly from `install_profile.json` (extracting the universal JAR and version profile with path checks) instead of relying on `--installClient`, which older installers do not support. Existing legacy Forge profiles are also reused instead of re-downloading.

## [1.6.5] - 2026-12-26

### Fixed

- **Ely.by sign-in without an embedded secret**: Token exchange and refresh now go through the server proxy instead of shipping the app secret in the launcher, and the proxy now accepts longer Ely.by authorization codes and refresh tokens. Invalid or missing UUIDs from account responses are now rejected instead of generating a random one.
- **Stronger Microsoft sign-in**: Added PKCE (`S256`) verification, cryptographic `state` generation, and duplicate query parameter checks during browser sign-in, and ensured the local callback listener closes cleanly.
- **Consistent offline player IDs**: Offline accounts now use Minecraft's standard deterministic UUID based on your username both in the account list and when starting the game, instead of generating a new random ID on every launch.
- **Pack preview safety & cleanup**: Reading unpacked resource packs, datapacks, and world icons now enforces file-size limits to avoid excessive memory usage, optional AI crash checks reuse a shared HTTP client, and an unused Forge installer dependency was removed.

## [1.6.4] - 2026-12-26

### Fixed

- **Safer dependency handling during mod updates**: Canceling or hitting an error while installing newly required dependencies no longer rolls back the already updated main mod.
- **Switching worlds during datapack update checks**: Changing the selected world while checking or applying datapack updates no longer mixes results between worlds.

## [1.6.3] - 2026-12-26

### Added

- **Updates for manually added CurseForge mods**: Checking for updates now matches manual `.jar` and `.zip` files using CurseForge fingerprints so they can be updated cleanly with backups and hash checks.
- **Required dependencies on mod updates**: Updating a mod from Modrinth or CurseForge now checks for newly required library mods, installs missing ones automatically, and reports any that could not be fetched without rolling back the main update.
- **Per-world datapack updates**: Check and update datapacks directly in **Edit Instance → Data Packs** for the selected world, with automatic backups before replacing existing archives.

### Changed

- **Faster CurseForge browsing**: Added short-term caching for CurseForge categories, project details, descriptions, and file lists in both the launcher and proxy worker so reopening projects feels faster and hits rate limits less often.

## [1.6.2] - 2026-12-26

### Added

- **Dark / Light theme switch**: Added a compact **Dark / Light** toggle to **Settings → Appearance** so you can switch between dark and light palettes live without editing config files. The chosen mode is saved automatically and works with all accent colors and **Material You**.

## [1.6.1] - 2026-12-26

### Changed

- **Crash Doctor disabled by default**: On fresh installs, the bundled Crash Doctor plugin is now installed turned off and can be enabled anytime in **Settings → Plugins** (existing user choices are preserved).

### Fixed

- **Theme switching on sidebar tabs & cards**: Sidebar icons and labels in **Settings** and **Edit Instance**, theme card borders and labels, the active **Apply** button border, and author profile cards now update immediately when switching between Dark, Light, Material You, and custom themes.
- **Safer custom data folder changes**: Changing or resetting the `.zenith` folder now waits until restart consistently across the launcher, flushes pending settings before copying, checks free disk space and running games, skips log/temp files and linked folders, and locks the setting when overridden by `ZENITH_APPDATA_DIR`.
- **Accounts, profiles & cache data safety**: Unreadable or temporarily locked `accounts.json`, `plugins_state.json`, and skin index files are backed up instead of wiped; tokens are never saved unencrypted if Windows encryption fails; **Clear Cache** keeps crash logs, old launcher logs, and saved content tracking; world backups never delete the previous archive before finishing; custom Java paths stay intact when a drive is temporarily offline; and reordering, renaming, or deleting profiles can no longer drop profiles or follow linked parent folders.
- **Downloads, updates & game launch safety**: Launcher updates block downgrades, verify the release tag and file hash again before running, and use the full Windows PowerShell path. Modpack updates roll back moved files and version info properly on failure, and `authlib-injector`, Forge, NeoForge, Modrinth, CurseForge, and Adoptium downloads verify file hashes and reject unsafe redirects. Imported profiles no longer carry over unsafe custom Java paths or launch flags, desktop shortcuts are created directly without temporary PowerShell scripts, and project page links only open `http://` and `https://` URLs.
- **Plugin permission & privacy hardening**: Plugin trust prompts stay above overlays and reset plugin theme overrides cleanly (including when two prompts overlap), file checks match the exact approved bytes, plugins can no longer bypass launch flag, file access, or hidden-file limits, and Crash Doctor strips more personal paths and tokens before optional AI checks while keeping automatic fixes inside the active profile's own folders.

## [1.6.0] - 2026-12-25

### Added

- **Full-page 3D skin & cape manager**: Click **Skin** next to any account to preview your character in 3D, switch Classic or Slim arms, toggle between cape and elytra preview, manage a local skin library (import from file, URL, or player name), reset your skin, or change active capes on Microsoft accounts.
- **In-place modpack updates**: Update an installed Modrinth or CurseForge modpack to a newer release while keeping your worlds, `options.txt`, `servers.dat`, custom icon, and manually added mods safe.
- **Optional file picker for Modrinth packs**: Choose which optional client files (such as shaders or extra mods) to include before installing a `.mrpack`.
- **Manual recovery for blocked CurseForge files**: When a pack contains files blocked from third-party downloads, Zenith now lists browser download links and lets you scan your Downloads folder, pick files, or drag and drop them instead of canceling the whole installation.
- **Custom launcher data folder (`.zenith`)**: Move where profiles, worlds, skins, plugins, and settings are stored right from **Settings → Game**, with a checkbox to copy existing data or switch cleanly without touching old files. Existing files are never deleted.
- **CurseForge API & AI Crash Doctor controls**: Add your own CurseForge API key and switch between the default proxy and direct `api.curseforge.com` in **Settings → Launcher**. AI Crash Doctor is now disabled by default and asks for explicit permission before sending sanitized crash logs.

### Changed

- **Modrinth & CurseForge export**: Exported `.mrpack` and CurseForge `.zip` archives now reference catalog mods, resource packs, shaders, and datapacks by download links/hashes or project/file IDs instead of bundling `.jar` files inside `overrides/`. Archives stay much smaller and follow platform publishing rules.
- **Cleaner skin manager & settings UI**: Replaced native radio buttons and cape dropdowns with theme-aware controls, stabilized action button sizes and tab switching on catalog detail pages, and tightened the **Interface Scaling** percentage box.

### Fixed

- CurseForge modpack files now install into the proper folders (`mods/`, `resourcepacks/`, `shaderpacks/`, `datapacks/`, `saves/`) based on content type instead of everything landing in `mods/`.
- Fixed 3D cape orientation (artwork faces outward on the back) and symmetric resting elytra wing alignment.
- Fixed user CurseForge API keys being sent when using the default proxy worker, protected modpack icons during updates, improved update rollback safety, and kept unrelated `saves/*.zip` files untouched during pack installation.

## [1.5.0] - 2026-12-25

### Added

- Added a **Material You** toggle in **Settings → Appearance** that softly tints surfaces, borders, buttons, and active highlights from your chosen accent color across both dark and light palettes.
- Moved **Background Particles** into a built-in plugin installed and enabled automatically with the launcher. All particle effects, leaf palettes, custom image sprites, drift physics, and snow settings now live under **Settings → Plugins**, keeping Appearance settings focused on theme, language, font, scale, and motion.

### Changed

- Simplified the **Import Instance** dialog by removing the duplicate source heading and right-hand card backing, and hiding the empty preview box until a file, folder, link, or error is shown.
- Streamlined the **Add to Instance** dialog by removing the left panel backing, the bottom profile counter, and the duplicate **Cancel** button, expanding the profile list with compact rows, a visible scrollbar, and recently played profiles sorted first.
- Removed the redundant **Add Server** heading inside the server dialog.

### Fixed

- Aligned the bottom divider above the account bar in the left sidebar with the divider above **Launch / Kill / Close** in the instance view, extended the sidebar section dividers edge-to-edge, and closed the rounded border around all four window corners.
- Fixed the dark slider thumb when **Material You** is enabled so it stays clearly visible against the slider track.
- Removed the extra divider line above the **Material You** toggle and tightened its spacing under the theme cards.
- Softened snowdrift edges on rounded cards so settled snow tapers naturally instead of ending in a flat vertical wall, and prevented background particles from drawing on top of instance dialogs such as **Add Server**.

## [1.4.6] - 2026-12-24

### Added

- Falling snowflakes can now burst into pixel shards when the cursor passes over them, with a toggle in Background Particles settings.
- Added a separate toggle to turn off mouse push on falling snowflakes without affecting snowdrift interaction.

### Changed

- Reorganized the Background Particles settings into clearer sections (Interaction, Dynamic Weather, and Motion & Appearance).
- Softened and widened the snowflake burst animation so shards spread naturally in all directions without forming a rigid ring.

### Fixed

- Turning off snowflake hover pop and mouse push now prevents falling snowflakes from disappearing when touched by the cursor.
- Skipped idle pixel-shard updates and rendering when no snowflake bursts are active.

## [1.4.5] - 2026-12-24

### Fixed

- When browsing both Modrinth and CurseForge together, faster results now appear immediately instead of waiting for the slower source to finish or time out.
- Lowered catalog search timeouts, streamed CurseForge responses as they arrive, and separated icon downloads from API requests so slow thumbnails no longer stall catalog browsing.

## [1.4.4] - 2026-12-17

### Changed

- Simplified the right side of Crash Doctor to show only the four clean profile summary lines (`Profile`, `Version`, `Mods`, `Exit`) aligned with the first fix card.

## [1.4.3] - 2026-12-17

### Changed

- Simplified the right side of Crash Doctor by removing the **Changes made** card and the border around profile summary lines, giving the error log box more room (`7–10` visible lines), and labeling the local rule fallback as **Offline (Very alpha)**.

### Fixed

- Fixed applied fix buttons in Crash Doctor staying active or highlighted after updating or disabling a mod, and prevented **Fix All** from both updating and disabling the same mod when conflicting suggestions appear.

## [1.4.2] - 2026-12-17

### Changed

- Redesigned Crash Doctor into a compact two-stage window that starts small while analyzing, expands smoothly once ready, places **Fix All** and **AI / Offline** in the bottom bar, and displays error lines in a clean console-style log box.

### Fixed

- Fixed Crash Doctor mod lookup and duplicate cleanup so it reliably activates AI diagnosis when available, searches both Modrinth and CurseForge with `.jar` verification (including container mods like Essential and OptiFine), and moves duplicate mod files safely into backups.
- Removed the inner border around inline fix error messages inside Crash Doctor cards and eliminated modal height jumps after applying fixes.

## [1.4.1] - 2026-12-17

### Fixed

- Fixed `Access is denied` errors on Windows when deleting, renaming, or changing the Minecraft version of profiles after opening their settings, mods, or other tabs.

## [1.4.0] - 2026-12-17

### Added

- Added AI-powered crash diagnosis to Crash Doctor with an **AI / Offline** switch in the header, personal path and token scrubbing before analysis, and quiet automatic fallback to local offline rules when unavailable.
- Added safe one-click recovery actions for AI suggestions (installing missing mods, updating or disabling mods with backups, updating the mod loader, switching Java, and raising RAM) with a progress bar while waiting and instant switching to Offline.

### Changed

- Redesigned Crash Doctor into a wider, compact two-column desktop modal so fixes, profile summary, and log excerpts stay visible side by side without clipping on smaller screens or higher display scaling.

## [1.3.10] - 2026-12-17

### Added

- Added a compact expandable update button in the title bar next to the window controls whenever an update is available, so you can reopen the update dialog anytime after dismissing it.

## [1.3.9] - 2026-12-17

### Added

- Added support for CurseForge data packs in the catalog.

### Fixed

- Fixed automatic language selection on first launch so Zenith matches your Windows language instead of falling back unexpectedly.
- Fixed automatic session token refresh before launching Minecraft so Microsoft and Ely.by logins stay valid.
- Improved JVM argument filtering and Java runtime verification to prevent invalid flags or mismatched Java versions from breaking game startup.
- Made importing modpacks and worlds (`.zip`, CurseForge, and Modrinth) more reliable, and preserved profile edit history when renaming or switching profiles.
- Preserved mod backups in Crash Doctor if a mod replacement fails and improved mod version range checks.
- Fixed catalog file lists, **Add to Instance** status updates, and navigation history when switching pages or canceling requests.

## [1.3.8] - 2026-12-16

### Added

- Added a subtle launcher version and author credit footer (`Zenith Launcher v1.3.8` and `by MrGiperTroll` with GitHub avatar and direct links) at the bottom of the Settings sidebar.

## [1.3.7] - 2026-12-16

### Fixed

- Fixed Crash Doctor false positives on Forge modpacks (space-separated SemVer ranges like `>=1.20 <=1.20.1`, Modrinth inline `mods = [{ ... }]` TOML tables, orphaned `[[dependencies.<other>]]` blocks, MC-prefixed mod versions, duplicate/coexisting JAR versions, and Jar-in-Jar artifact provides) and deferred static-audit cards when crash logs already identify an explicit root cause (Crash Doctor `2.4.3`).
- Fixed Forge **Latest (Auto)** selecting older builds instead of the newest numeric version (for example, `47.4.10` over `47.4.9`).
- Fixed window resolution drifting when typing dimensions with **Lock aspect ratio** enabled.
- Fixed CurseForge maps leaving raw `.zip` archives or overwriting files in `saves/` — worlds now extract cleanly into their own folder across all install flows.
- Fixed installing catalog mods and content into the selected profile so required mod dependencies are installed automatically, installed status updates immediately, and chosen versions (including data packs and modpacks) are preserved.
- Fixed renaming a world in profile settings not saving to `level.dat`, and fixed desktop world shortcuts to launch directly into the chosen singleplayer world.
- Fixed profile renaming safety when switching profiles mid-edit and prevented background file-operation errors from crashing the UI.
- Fixed closing the browser during sign-in showing a red error banner — sign-in now cancels quietly.
- Added the ability to cancel an in-progress launcher update download cleanly from the update dialog.

## [1.3.6] - 2026-12-16

### Fixed

- Fixed Crash Doctor reporting false missing-dependency and wrong-loader errors on Forge modpacks (including mods using `${file.jarVersion}`, universal multi-loader JARs, and bundled Forge Jar-in-Jar libraries).
- Added detection for outdated Forge, NeoForge, Fabric Loader, and Quilt Loader versions in Crash Doctor so the real loader-version error is shown clearly at the top.
- Fixed Crash Doctor install buttons staying active after a dependency or mod has already been installed — they now switch to a disabled "Installed" state.
- Fixed vertical scrollbar dragging across the launcher and improved modal scrolling responsiveness.

## [1.3.5] - 2026-12-16

### Fixed

- Fixed Crash Doctor hitting its memory limit and stopping with an error on large modpacks (300+ mods) and long game sessions.
- Fixed Crash Doctor not reading newly generated Forge FML crash report files reliably when diagnosing mod-loading errors.

## [1.3.4] - 2026-12-16

### Changed

- Simplified the update dialog to a cleaner, compact layout showing the version change, a link to full release notes in your browser, download progress, and clear error feedback with a manual download link if anything fails.

### Fixed

- Fixed built-in auto-updates failing on GitHub release downloads and when installing into folders with spaces or non-Latin characters.
- Improved Crash Doctor to catch Forge and Fabric mod-loading error screens even when the game window is closed cleanly, and to list every missing or incompatible dependency, duplicate mod, and Mixin error from a crash report.

## [1.3.3] - 2026-12-15

### Changed

- The built-in Crash Doctor is now enabled by default on new installations so Minecraft crash reports are explained automatically.
- Clicking **Play** before adding an account now opens the Accounts screen so you can sign in with Microsoft, Ely.by, or create an offline profile instead of silently launching as `Steve`.
- The launcher window now fits smaller screens and 125–175% Windows display scaling so the bottom Play bar never hides behind the Windows taskbar.

### Fixed

- Microsoft and Ely.by sign-in now show the actual error message when login fails, allow up to 5 minutes to finish signing in, and no longer fail if the browser sends an extra request or closes right after sign-in completes.
- If the launcher ever fails to start, it now shows a Windows error dialog with the exact path to `crash.log` instead of closing silently.
- Built-in updates now verify the downloaded installer's SHA-256 checksum before launching it.
- Fixed a crash in Crash Doctor during long game sessions, tightened plugin permission and file-access checks, and prevented plugins from blocking the interface during network requests.
- Hardened catalog version loading, ZIP modpack errors, multiplayer server list (`servers.dat`) reading, and switching between profile tabs and the server manager.

## [1.3.2] - 2026-12-15

### Changed

- Updated profile editor sidebar icons for a cleaner, more consistent look.
- Added clickable column sorting in the project Versions table.
- Added a hint in Profile Settings reminding you that memory flags (`-Xmx` / `-Xms`) are managed by the RAM slider above.

### Fixed

- Catalog tabs no longer get stuck loading when one source fails or times out — results from the other source still appear and loading always clears cleanly.
- Author names now display reliably on catalog cards, and the `Installed` badge stays in sync across catalog cards and project pages.
- Screenshot previews in the profile editor load cleanly again, and the Worlds tab icon aligns properly.
- Switching tabs in Launcher Settings is now smooth without layout jumps.

## [1.3.1] - 2026-12-15

### Fixed

- Automatic and manual update checks now use the GitHub release page when GitHub limits requests from your network.

## [1.3.0] - 2026-12-15

### Added
- Plugin API v3 lets plugins add pages with their own links, redirect navigation, and customize or replace screens, tabs, and dialogs.
- Plugins can add catalog sources alongside Modrinth and CurseForge and change how Zenith handles searches, downloads, and game launches.
- Plugins can exchange messages, register commands and keyboard shortcuts, and check or cancel an action before it runs or respond when it finishes.
- A new UI builder lets plugins use built-in controls that disconnect when the plugin unloads. JavaScript styles and other interface changes now apply as new items appear on screen.

### Changed
- Zenith starts faster and uses less memory by waiting until you open a dialog to load it.
- The first visit to Profiles now shows how to create a profile or import an existing one.
- The bottom launch bar opens more smoothly as Minecraft starts.
- Catalog searches now tell you when a source fails to respond, even if another source returns results.

### Fixed
- A locked or unreadable profile list, settings file, or multiplayer server list (`servers.dat`) can no longer be overwritten with empty data or defaults.
- Zenith skips unreadable profile folders during discovery and restores the original folder name if it can't save a rename.
- You can no longer delete a profile, rename its folder, or change its Minecraft version in place while the game is starting or running.
- Interrupted downloads resume only when the server confirms the file hasn't changed.
- Light themes now use the selected colors throughout the launcher, and navigation labels are easier to read.
- The update window now shows readable release notes without raw HTML from GitHub.

## [1.2.0] - 2026-12-14

### Added
- Search Modrinth and CurseForge together in one catalog — browse globally or open the catalog straight from a profile to install mods, modpacks, resource packs, shaders, and datapacks directly into it.
- 1-click updates for installed mods, resource packs, shaders, and datapacks inside any profile, with automatic rollback if an update fails.
- Change a profile's Minecraft version and mod loader in place or on a copy (**Create as new profile**), with mod compatibility checking.
- Automatic background sync when profile folders or mod files change on disk.
- Faster game log viewer that handles large logs smoothly and keeps output visible after Minecraft closes or crashes.

### Changed
- Removed the old hidden local server hosting tab so the Servers section stays focused on your multiplayer server list.
- Installing a mod now downloads all required dependencies automatically and matches your profile's exact Minecraft version and mod loader.
- Large modpack and file downloads now resume after a network drop instead of restarting from scratch.
- Improved smooth scrolling, lazy-loaded gallery images, theme-aware shadows, and native toggle switch animations.
- Finished translating remaining status and operation messages across all 6 languages.

### Fixed
- Deleting a Shared or Family profile no longer removes worlds used by other profiles, and shared profiles no longer disappear on reload.
- Swapping or restoring worlds now rolls back cleanly if a file operation fails midway.
- Uninstalling a modpack no longer touches another profile with a similar name, and removing a mod like `sodium` no longer affects `sodium-extra`.
- Manually copying a profile folder on disk no longer causes edits to overwrite the original profile.
- Interrupted modpack downloads and imports are no longer marked as installed before every file finishes cleanly.
- Fixed multiplayer server list (`servers.dat`) deletion matching and prevented oversized server icons from corrupting entries.
- Protected profile edits, settings changes, and ZIP exports against incomplete writes and fixed cache cleanup freed-space totals.
- Fixed cancelling and immediately restarting a launch, and fixed the launcher staying stuck on "Running" when Minecraft exits immediately.
- Added Java 11 and Java 16 slots, kept custom user Java paths intact, and fixed paths with spaces in JVM arguments.
- Launching from a desktop shortcut now forwards cleanly to an already open launcher window.
- Adding a second Microsoft account now opens the account picker instead of reusing the current account.
- Fixed memory leaks in the catalog, project galleries, and page switching.
- Pressing `Space` or `Enter` in Settings or modal dialogs no longer starts Minecraft.
- Update checks now show an error when offline instead of reporting no updates available.
- Isolated Crash Doctor logs per game session, fixed out-of-memory errors on large Fabric mods with bundled sub-mods, and prevented slow plugins from blocking log reading.

## [1.1.4] - 2026-12-12

### Added
- Support for JavaScript and .NET plugins with permission prompts and trust checks before enabling.
- Built-in Crash Doctor that reads game logs as you play, spots Forge and Fabric mod conflicts, and offers automatic dependency fixes.
- Plugin API guide automatically synced to the plugins folder.

### Fixed
- RAM slider changes now save reliably when leaving settings, and the bottom launch bar progress transition is smoother.
- Fixed bundled plugin paths in the Windows installer build script.

## [1.1.3] - 2026-11-28

### Added
- Changing themes and accent colors now applies right away without restarting the launcher.
- Added the ability to cancel a game launch while files are still preparing.

### Changed
- Improved download speed and reduced stutters while downloading large mods and modpacks.
- Made saving profiles and accounts safer against unexpected crashes.

### Fixed
- Blocked unsafe file paths when extracting modpacks and imported archives.
- Fixed opening profile folders in Explorer when a folder had not been created yet, and improved how Java paths are displayed.

## [1.1.2] - 2026-11-26

### Added
- Interactive background snow drifts that react to your cursor, falling sakura leaves, and collapsible particle controls in Settings.
- Completed translations across all 6 languages: English, Ukrainian, Russian, Turkish, German, and French.

### Fixed
- Fixed lag when switching particle effects, tab flicker, and snow drift edge jitter.

## [1.1.1] - 2026-11-25

### Added
- Smoother page transitions, catalog loading placeholders, and Minecraft particle sprites.
- System tray options, direct UI scale percentage input in Appearance, and a full-size screenshot viewer.

### Fixed
- Fixed launching Minecraft 1.8.9 and added a security fix for CVE-2026-114938.
- Kept custom user-selected Java paths instead of replacing them automatically.
- Fixed non-ASCII file paths and clean exit from the system tray during auto-updates.

## [1.1.0] - 2026-11-24

### Changed
- Rebranded the launcher to Zenith Launcher and moved launcher data cleanly to `%AppData%\.zenith\`.

## [1.0.9] - 2026-11-10

### Changed
- Replaced the category sidebar with a compact dropdown filter in the catalog toolbar.
- Made the Add to Instance dialog more compact and easier to click.
- Faster startup by loading Discord Rich Presence and background checks after the window opens.

### Fixed
- Fixed category filtering for resource packs, shaders, and mods on Modrinth and CurseForge.
- Fixed layout jumps when switching tabs or loading catalog pages.
- Fixed duplicate search results when browsing both Modrinth and CurseForge at the same time.

## [1.0.5] - 2026-10-11

### Added
- Update dialog showing release notes, version changes, and download progress.
- Dark-themed Windows installer with automatic restart after updating.

### Fixed
- Fixed memory growth on the Servers page, background particle freezes, and theme flashing on startup.

## [1.0.3] - 2025-08-25

### Changed
- Launcher title bar now displays the current version.
- Improved silent installer behavior for smoother updates.

## [1.0.2] - 2025-08-25

### Changed
- Improved the update notification window and silent update flow across all 6 languages.

### Fixed
- Fixed the Discord Rich Presence release link and installer filename during updates.

## [1.0.1] - 2025-08-25

### Fixed
- Updated repository URL and project metadata.

## [1.0.0] - 2025-08-25

### Added
- Initial release of Zenith Launcher for Windows with Microsoft, Ely.by, and Offline accounts, Modrinth & CurseForge browsing, Fabric/Forge/NeoForge/Quilt/OptiFine support, automatic Java management, Discord Rich Presence, crash analysis, auto-updates, 6 languages, and a dark-mode Windows installer.

[Unreleased]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.8...HEAD
[1.8.8]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.7...v1.8.8
[1.8.7]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.6...v1.8.7
[1.8.1]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.0...v1.8.1
[1.8.0]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.7.7...v1.8.0
[1.7.7]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.7.6...v1.7.7
[1.7.6]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.7.5...v1.7.6
[1.7.5]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.7.4...v1.7.5
[1.3.1]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.4...v1.2.0
[1.1.4]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.3...v1.1.4
[1.1.3]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.2...v1.1.3
[1.1.2]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.9...v1.1.0
[1.0.9]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.8...v1.0.9
[1.0.5]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.4...v1.0.5
[1.0.3]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.2...v1.0.3
[1.0.2]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/MrGiperTroll/Zenith-Launcher/commits/v1.0.0

[1.8.5]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.4...v1.8.5
[1.8.4]: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.3...v1.8.4
