<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.0/ZenithLauncher_Setup_v1.7.0.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.0/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). Portable build: [ZenithLauncher_Portable_v1.7.0.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.0/ZenithLauncher_Portable_v1.7.0.zip).

### What's New

- **New full translations**: Added Spanish (`Español`), Brazilian Portuguese (`Português (Brasil)`), Polish (`Polski`), and Klingon (`tlhIngan Hol`).
- **Additional languages window**: Click **+ Add** next to the language menu in **Settings → Appearance** to search, download, switch, or remove any language—including standard languages and extra community/exotic packs (Italian, Czech, Kazakh, Belarusian, Chinese, Japanese, Korean, Pirate Speak, LOLCAT, Esperanto, Latin, Runic, Klingon pIqaD, and more). Partial packs fall back to English for untranslated lines.
- **Built-in Klingon pIqaD font & automatic font switching**: Bundled the `pIqaD qolqoS` font (SIL OFL) so Klingon pIqaD works out of the box, made the active font indicator inside the languages window clickable, and automatically pick a compatible font when a language needs one.
- **Opt-in translation editor mode**: Running with `--edit-l10n` lets translators double-click labels to edit them live and save changes to `translations_<lang>.txt`.

### Fixes & Polish

- **No more missing-glyph squares**: Added font fallback support across all built-in and custom font styles so rare scripts render cleanly instead of empty boxes.
- **Translation cleanup across all full languages**: Reviewed and corrected phrasing, grammar, terminology, and register across Russian, Ukrainian, German, French, Turkish, Spanish, Brazilian Portuguese, Polish, and Klingon.
- **Stable list order**: Downloading, activating, or removing languages keeps every row in place instead of jumping around.

**Full Changelog**: https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.6.10...v1.7.0
