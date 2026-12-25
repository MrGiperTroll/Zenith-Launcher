<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.0/ZenithLauncher_Setup_v1.6.0.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.6.0/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md).

### What's New

- **3D Skin & Cape Manager**: Click **Skin** next to an account in **Manage Accounts** to preview your character in 3D, switch Classic or Slim arms, preview capes and elytra, manage a local skin library (import from file, URL, or player name), reset your skin, and swap capes on Microsoft accounts.
- **In-Place Modpack Updates**: Update an installed Modrinth or CurseForge modpack to a newer version while keeping your worlds, settings, server list, custom icon, and manually added mods safe.
- **Optional Files for `.mrpack` Packs**: Pick which optional client files (such as shaders or extra mods) to install before creating the profile.
- **Manual Recovery for Blocked CurseForge Files**: If a modpack includes files that cannot be downloaded automatically, Zenith opens a list of direct download links and matches files from your Downloads folder, file picker, or drag-and-drop instead of aborting the install.
- **Custom Data Folder (`.zenith`)**: Choose a different folder or drive for profiles, worlds, skins, plugins, and settings in **Settings → Game**, with a checkbox to either copy existing data over or switch without moving anything. Existing files are never deleted.
- **CurseForge API Key & AI Crash Doctor Consent**: Enter your own CurseForge API key and switch to direct `api.curseforge.com` in **Settings → Launcher**. AI crash analysis is now off by default and asks before sending sanitized crash logs.

### Exporting & Modpack Fixes

- Exported `.mrpack` and CurseForge `.zip` packs now list catalog mods, shaders, resource packs, and datapacks by link/hash or project ID instead of copying `.jar` files into `overrides/`.
- CurseForge modpack installs now place resource packs, shaders, datapacks, and worlds in the right folders instead of putting everything into `mods/`.
- Fixed user CurseForge API keys being sent to the default proxy, protected custom pack icons during updates, strengthened update rollbacks, and left unrelated `saves/*.zip` files untouched.

### Interface & 3D Fixes

- Made **Install**, **Cancel**, **Installed**, **Reinstall**, and **Installing** buttons on project pages the same size and removed the sideways shift when switching tabs.
- Fixed the 3D cape facing backwards, aligned resting elytra wings symmetrically, and switched skin manager dropdowns and Classic/Slim buttons to follow your active theme.
- Tightened the **Interface Scaling** percentage box and aligned the **Elytra preview** toggle neatly beneath the cape dropdown.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.5.0...v1.6.0
