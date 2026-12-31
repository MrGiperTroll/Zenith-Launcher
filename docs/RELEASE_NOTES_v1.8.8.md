> **Windows download notice**
> The 1.8.8 installer and portable launcher are not signed with Windows Authenticode under a one-time owner exception. The project signature authenticates installer metadata, not the Windows publisher or the portable archive. Windows may still warn about the publisher. Stop if antivirus flags a file.

<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.8/ZenithLauncher_Setup_v1.8.8.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Installed copies of 1.8.6 or 1.8.7 with the project key can verify this update using the signed installer metadata. For 1.8.5 or earlier, download and verify the installer manually. Portable copies require a manual update.

Compare the download against [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.8/SHA256SUMS.txt) and see [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). For a portable copy, download [ZenithLauncher_Portable_v1.8.8.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.8/ZenithLauncher_Portable_v1.8.8.zip).

[UpdateManifest.json](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.8/UpdateManifest.json) and [UpdateManifest.sig](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.8.8/UpdateManifest.sig) authenticate installer metadata. See the [code signing policy](https://github.com/MrGiperTroll/Zenith-Launcher/blob/v1.8.8/docs/CODE_SIGNING.md).

### Interface and motion

- Pages slide together when switching sections, catalog categories and settings tabs. The selected tab marker moves with the selection instead of jumping.
- In **Settings → Appearance**, choose a motion preset or adjust the speed and inertia of navigation and catalog movement separately. Dropdowns, secondary effects and smooth scrolling have their own switches.
- The restrained preset keeps frequently used actions short. Reduced motion and the Windows animation setting take priority.
- Dropdowns use the launcher's existing controls and theme colors, including their opening and pressed states. Forge and Vanilla icons have transparent backgrounds, and CurseForge in the catalog uses an orange version of the anvil with its own text label; the regular Forge icon stays unchanged.
- The account switcher keeps its footer in place when accounts change, unavailable actions stay visible but disabled, and the empty-profile screen and animation-settings arrow are aligned. Ely.by uses an original pixel-letter mark.

### Snow and weather

- Enable the optional even-settling behavior in Background Particles to allow some snowflakes to reach lower surfaces.
- Correct snow accumulation during page transitions so it stays aligned with moving objects and no longer repeatedly rebuilds unchanged shapes.
- Rear particles now sit behind card edges while foreground particles stay visible, and snow, autumn-leaf and sakura piles respect the chosen height and available surface width.

### Catalog and responsiveness

- Keep matching results when returning to a catalog category, and release obsolete pages and gallery images.
- Prepare the version filter away from the interface thread, avoid unnecessary storage work and retain transfer status when navigating.
- Project cards distinguish loading thumbnails from missing images.
- The Ely.by OAuth relay handles provider responses without forwarding login credentials through redirects, correcting a sign-in failure.

[Full changelog](https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.8.7...v1.8.8)