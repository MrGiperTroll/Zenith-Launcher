<p>
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.0/ZenithLauncher_Setup_v1.3.0.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
</p>

Check your download against [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.0/SHA256SUMS.txt). See [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md) for verification and SmartScreen details.

### What's New in Plugin API v3

- **More places to find mods and modpacks.** Plugins can add sources to the catalog. Search them alongside Modrinth and CurseForge or pick just one in the source filter.
- **Custom pages and dialogs.** Plugins can give their pages a `zenith://` link, redirect you when you open a page, or change what appears in a built-in screen, tab, or dialog. Back and Forward work on plugin pages too.
- **Changes that follow you as you browse.** Plugin tweaks and JavaScript styles now apply to items as you scroll them into view, including results that arrive after the page opens.
- **Commands and shortcuts.** Plugins can share messages, run each other's commands, and let you trigger actions from the keyboard.
- **More control over launcher actions.** Plugins can change how Zenith searches, downloads files, or starts Minecraft. They can also check or cancel a profile edit or mod install before it goes through and react when it succeeds.
- **A new way to build plugin menus.** Plugin authors can use Zenith's own buttons, fields, and layouts. When you disable a plugin, its controls stop calling it and Zenith undoes its changes to the interface.

### Profiles, Servers & Downloads

- If Zenith can't read your profile list or settings because a file is locked or damaged, it leaves the file alone. Creating or importing a profile also stops if Zenith can't save it to the list.
- When scanning folders, Zenith skips profiles whose details it can't read. If you rename a profile and the list fails to save, Zenith puts the folder back under its original name.
- While Minecraft is starting or running, you can't delete the profile in use, rename its folder, or change its game version or mod loader in place.
- If the multiplayer server list (`servers.dat`) is locked or damaged, Zenith blocks edits so adding a server can't wipe out the others.
- After a connection drops, Zenith checks that the server still has the same file. If it can't confirm a match, it restarts the download so you don't end up with parts of two different versions.

### Startup & Interface

- Zenith opens faster and uses less memory. It now waits until you need a dialog to load it.
- On your first visit to **Profiles**, you can choose between creating a new profile and importing one you already play.
- The bottom launch bar opens more smoothly and shows progress as Minecraft gets ready.
- The catalog now tells you when a source couldn't be reached and when your search simply found no matches.
- Light themes now respect your color choices, and the selected page is easier to spot in the sidebar.
- The update window strips HTML from GitHub release notes, so you can read the changes without seeing image tags or other markup.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.2.0...v1.3.0
