using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Localization;
using ZenithLauncher.Services.Localization.Locales;
using ZenithLauncher.Services.Shell;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels.Dialogs;

namespace ZenithLauncher.Tests;

public class LanguageSelectionAndFontSupportTests
{
    [Fact]
    public void CoreLanguages_AndExtraLanguages_NormalizeAndApplyCleanly()
    {
        var previous = L10n.CurrentDisplay;
        var previousAdded = L10n.SerializeAddedExtraCodes();
        try
        {
            Assert.Equal("Español", LauncherConfigQueue.NormalizeStoredLanguage("es"));
            Assert.Equal("Português (Brasil)", LauncherConfigQueue.NormalizeStoredLanguage("pt-BR"));
            Assert.Equal("Português (Brasil)", LauncherConfigQueue.NormalizeStoredLanguage("pt"));
            Assert.Equal("Polski", LauncherConfigQueue.NormalizeStoredLanguage("pl"));
            Assert.Equal("tlhIngan Hol", LauncherConfigQueue.NormalizeStoredLanguage("tlh"));

            L10n.SetAddedExtraLanguages(string.Empty);
            Assert.Contains("Español", L10n.LanguageDisplayNames);
            Assert.Contains("Português (Brasil)", L10n.LanguageDisplayNames);
            Assert.Contains("Polski", L10n.LanguageDisplayNames);

            Assert.True(L10n.AddExtraLanguage("tlh"));
            Assert.False(L10n.AddExtraLanguage("tlh"));
            Assert.Contains("tlhIngan Hol", L10n.LanguageDisplayNames);

            L10n.ApplyDisplay("tlhIngan Hol");
            Assert.Equal("tlh", L10n.CurrentLanguage);
            Assert.Equal("Quj", L10n.T("btn_play"));
            Assert.NotEqual("OptiFine Mirror Notice", L10n.T("of_mirror_warn_title"));

            // Partial extra packs still fall back to English for untranslated keys.
            L10n.ApplyDisplay("Pirate Speak");
            Assert.Equal("en-PT", L10n.CurrentLanguage);
            Assert.Equal("OptiFine Mirror Notice", L10n.T("of_mirror_warn_title"));
            L10n.RemoveExtraLanguage("en-PT");

            L10n.ApplyDisplay("Español");
            Assert.Equal("es", L10n.CurrentLanguage);
            Assert.NotEqual("Play", L10n.T("btn_play"));

            L10n.ApplyDisplay("Português (Brasil)");
            Assert.Equal("pt-BR", L10n.CurrentLanguage);
            Assert.NotEqual("Play", L10n.T("btn_play"));

            L10n.ApplyDisplay("Polski");
            Assert.Equal("pl", L10n.CurrentLanguage);
            Assert.NotEqual("Play", L10n.T("btn_play"));

            Assert.True(L10n.RemoveExtraLanguage("tlh"));
            Assert.DoesNotContain("tlhIngan Hol", L10n.LanguageDisplayNames);
        }
        finally
        {
            L10n.SetAddedExtraLanguages(previousAdded);
            L10n.ApplyDisplay(previous);
        }
    }

    [AvaloniaFact]
    public void FontSupportChecker_DetectsUnsupportedScriptsForMinecraftFont()
    {
        var prevStyle = ZenithTheme.CurrentFontStyle;
        var prevCustom = ZenithTheme.CurrentCustomFontPath;
        try
        {
            ZenithTheme.ApplyFont("Minecraft");

            var klingonPiqad = ExtraLanguages.FindByCode("tlh-Piqd")!;
            var klingonLatin = ExtraLanguages.FindByCode("tlh")!;
            var cjk = ExtraLanguages.FindByCode("zh-CN")!;
            var runic = ExtraLanguages.FindByCode("non-Runr")!;

            Assert.True(FontSupportChecker.CheckSupport(klingonLatin.SampleChars).IsSupported);
            Assert.True(FontSupportChecker.CheckSupport(runic.SampleChars).IsSupported);
            Assert.False(FontSupportChecker.CheckSupport(klingonPiqad.SampleChars).IsSupported);
            Assert.False(FontSupportChecker.CheckSupport(cjk.SampleChars).IsSupported);
        }
        finally
        {
            ZenithTheme.ApplyFont(prevStyle, prevCustom);
        }
    }

    [AvaloniaFact]
    public void AddLanguageViewModel_FiltersDimsUnsupportedAndManagesAdditions()
    {
        var prevLang = L10n.CurrentDisplay;
        var prevAdded = L10n.SerializeAddedExtraCodes();
        var prevStyle = ZenithTheme.CurrentFontStyle;
        var prevCustom = ZenithTheme.CurrentCustomFontPath;
        using var vm = new AddLanguageViewModel();
        try
        {
            L10n.SetAddedExtraLanguages(string.Empty);
            ZenithTheme.ApplyFont("Minecraft");
            vm.Open();

            vm.SearchQuery = "Klingon";
            Assert.Equal(2, vm.FilteredLanguages.Count);
            var latin = vm.FilteredLanguages.Single(x => x.Code == "tlh");
            var piqad = vm.FilteredLanguages.Single(x => x.Code == "tlh-Piqd");
            Assert.True(latin.IsSupportedByFont);
            Assert.True(latin.IsPrimaryActionEnabled);
            Assert.Equal("tlhIngan Hol", latin.DisplayTitle);
            Assert.False(piqad.IsSupportedByFont);
            Assert.True(piqad.CanAutoSwitchFont);
            Assert.True(piqad.IsAvailable);
            Assert.True(piqad.IsPrimaryActionEnabled);
            Assert.Equal("pIqaD", piqad.SuggestedFontStyle);
            // Unsupported native script falls back to readable EnglishName until pIqaD is active.
            Assert.Equal("Klingon (pIqaD)", piqad.DisplayTitle);

            // First click ("Add") only adds pIqaD without switching font or active language.
            vm.AddOrUseLanguageCommand.Execute(piqad);
            Assert.True(L10n.IsExtraLanguageAdded("tlh-Piqd"));
            Assert.Equal("Minecraft", ZenithTheme.CurrentFontStyle);
            // Second click ("Use") activates pIqaD and auto-switches to the bundled pIqaD qolqoS font.
            piqad = vm.FilteredLanguages.Single(x => x.Code == "tlh-Piqd");
            Assert.True(piqad.IsAdded);
            vm.AddOrUseLanguageCommand.Execute(piqad);
            Assert.Equal("pIqaD", ZenithTheme.CurrentFontStyle);
            Assert.True(FontSupportChecker.CheckSupport(piqad.SampleChars).IsSupported);
            L10n.RemoveExtraLanguage("tlh-Piqd");
            ZenithTheme.ApplyFont("Minecraft");
            vm.RefreshItems();
            latin = vm.FilteredLanguages.Single(x => x.Code == "tlh");

            // Adding supported language persists it in L10n without activating it.
            vm.AddOrUseLanguageCommand.Execute(latin);
            Assert.True(L10n.IsExtraLanguageAdded("tlh"));

            // Removing clears it again.
            var updatedLatin = vm.FilteredLanguages.Single(x => x.Code == "tlh");
            Assert.True(updatedLatin.IsAdded);
            vm.RemoveLanguageCommand.Execute(updatedLatin);
            Assert.False(L10n.IsExtraLanguageAdded("tlh"));

            // Switching font via the modal font picker updates ActiveFontName and auto-switches when needed.
            var sansOpt = vm.FontOptions.Single(f => f.StyleKey == "Sans");
            vm.SelectFontStyleCommand.Execute(sansOpt);
            Assert.Equal("Sans", ZenithTheme.CurrentFontStyle);

            vm.SearchQuery = "Runic";
            var runic = vm.FilteredLanguages.Single(x => x.Code == "non-Runr");
            Assert.False(runic.IsSupportedByFont);
            Assert.True(runic.CanAutoSwitchFont);
            Assert.Equal("Minecraft", runic.SuggestedFontStyle);
            Assert.DoesNotContain("→", runic.StatusHint);
            vm.AddOrUseLanguageCommand.Execute(runic);
            Assert.True(L10n.IsExtraLanguageAdded("non-Runr"));
            Assert.Equal("Sans", ZenithTheme.CurrentFontStyle);
            runic = vm.FilteredLanguages.Single(x => x.Code == "non-Runr");
            vm.AddOrUseLanguageCommand.Execute(runic);
            Assert.Equal("Minecraft", ZenithTheme.CurrentFontStyle);
            L10n.RemoveExtraLanguage("non-Runr");

            // Confirm auto-switched system font family resolves without single-quote fallback bugs.
            vm.SearchQuery = "Chinese";
            var zh = vm.FilteredLanguages.Single(x => x.Code == "zh-CN");
            Assert.True(zh.IsAvailable);
            Assert.DoesNotContain("→", zh.StatusHint);
            vm.AddOrUseLanguageCommand.Execute(zh);
            Assert.True(L10n.IsExtraLanguageAdded("zh-CN"));
            zh = vm.FilteredLanguages.Single(x => x.Code == "zh-CN");
            vm.AddOrUseLanguageCommand.Execute(zh);
            Assert.Equal("Microsoft YaHei UI", ZenithTheme.CurrentFontStyle);
            Assert.True(FontSupportChecker.CheckSupport(zh.SampleChars).IsSupported);
            L10n.RemoveExtraLanguage("zh-CN");

            vm.SearchQuery = string.Empty;
            var orderBefore = vm.FilteredLanguages.Select(x => x.Code).ToArray();
            Assert.Equal(AddLanguageViewModel.TotalCatalogCount, vm.FilteredLanguages.Count);
            Assert.Contains(vm.FilteredLanguages, x => x.Code == "en" && x.IsCore && x.IsAdded && x.ShowRemoveButton);
            Assert.Contains(vm.FilteredLanguages, x => x.Code == "ru" && x.IsCore && x.IsAdded && x.ShowRemoveButton);
            var target = vm.FilteredLanguages.Single(x => x.Code == "tlh");
            vm.AddOrUseLanguageCommand.Execute(target);
            var orderAfter = vm.FilteredLanguages.Select(x => x.Code).ToArray();
            Assert.Equal(orderBefore, orderAfter);
            L10n.RemoveExtraLanguage("tlh");
            Assert.Equal(AddLanguageViewModel.TotalCatalogCount, vm.FilteredLanguages.Count);

            // Standard languages can be removed from the dropdown and re-added via Download.
            var prevRemoved = L10n.SerializeRemovedCoreCodes();
            try
            {
                var deItem = vm.FilteredLanguages.Single(x => x.Code == "de");
                Assert.True(deItem.ShowRemoveButton);
                vm.RemoveLanguageCommand.Execute(deItem);
                Assert.DoesNotContain("Deutsch", L10n.LanguageDisplayNames);

                var removedDe = vm.FilteredLanguages.Single(x => x.Code == "de");
                Assert.False(removedDe.IsAdded);
                Assert.True(removedDe.IsDownloadAction);

                vm.AddOrUseLanguageCommand.Execute(removedDe);
                Assert.Contains("Deutsch", L10n.LanguageDisplayNames);
            }
            finally
            {
                L10n.SetRemovedCoreLanguages(prevRemoved);
            }
        }
        finally
        {
            vm.Close();
            ZenithTheme.ApplyFont(prevStyle, prevCustom);
            L10n.SetAddedExtraLanguages(prevAdded);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [Fact]
    public void TranslationEditorService_PersistsEscapedOverridesAtomically()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ZenithL10nEditorTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            TranslationEditorService.OverrideDirectoryOverrideForTests = tempDir;
            TranslationEditorService.ResetCacheForTests();

            var path = TranslationEditorService.SetOverride("tlh", "btn_play", "yIQuj\nDaH!");
            Assert.True(File.Exists(path));
            Assert.Equal("translations_tlh.txt", Path.GetFileName(path));
            Assert.Contains("btn_play = yIQuj\\nDaH!", File.ReadAllText(path));

            // Reload from disk.
            TranslationEditorService.ResetCacheForTests();
            Assert.True(TranslationEditorService.TryGetOverride("tlh", "btn_play", out var loaded));
            Assert.Equal("yIQuj\nDaH!", loaded);
            Assert.True(TranslationEditorService.HasOverride("tlh", "btn_play"));

            TranslationEditorService.RemoveOverride("tlh", "btn_play");
            Assert.False(TranslationEditorService.HasOverride("tlh", "btn_play"));
        }
        finally
        {
            TranslationEditorService.OverrideDirectoryOverrideForTests = null;
            TranslationEditorService.ResetCacheForTests();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public void AllFontStyles_RenderZeroTofuSquaresAcrossAllLanguagesAndLocales()
    {
        var prevStyle = ZenithTheme.CurrentFontStyle;
        var prevCustom = ZenithTheme.CurrentCustomFontPath;
        try
        {
            var dicts = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["en"] = LocaleEn.Strings, ["ru"] = LocaleRu.Strings, ["uk"] = LocaleUk.Strings,
                ["de"] = LocaleDe.Strings, ["fr"] = LocaleFr.Strings, ["tr"] = LocaleTr.Strings,
                ["es"] = LocaleEs.Strings, ["pt-BR"] = LocalePtBr.Strings, ["pl"] = LocalePl.Strings,
                ["tlh"] = LocaleTlh.Strings,
            };
            foreach (var extra in ExtraLanguages.All)
            {
                if (!dicts.ContainsKey(extra.Code))
                    dicts[extra.Code] = extra.Strings;
            }

            foreach (var style in new[] { "Sans", "Minecraft", "Serif", "Monospace", "System Default", "pIqaD" })
            {
                ZenithTheme.ApplyFont(style);
                var ff = (FontFamily)Application.Current!.Resources["AppFontFamily"]!;
                var tf = new Typeface(ff);

                foreach (var extra in ExtraLanguages.All)
                {
                    AssertNoTofuSquares(style, extra.Code, extra.NativeName, tf);
                    AssertNoTofuSquares(style, extra.Code, extra.SampleChars, tf);
                }

                foreach (var (code, dict) in dicts)
                {
                    foreach (var val in dict.Values)
                        AssertNoTofuSquares(style, code, val, tf);
                }
            }
        }
        finally
        {
            ZenithTheme.ApplyFont(prevStyle, prevCustom);
        }
    }

    private static void AssertNoTofuSquares(string style, string code, string text, Typeface typeface)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var layout = new TextLayout(text, typeface, 13, Brushes.White);
        foreach (var line in layout.TextLines)
        {
            foreach (var run in line.TextRuns)
            {
                if (run is not ShapedTextRun shaped)
                    continue;
                for (int i = 0; i < shaped.ShapedBuffer.Length; i++)
                {
                    Assert.True(
                        shaped.ShapedBuffer[i].GlyphIndex != 0,
                        $"Tofu square (glyph 0) for font '{style}' in locale '{code}' text '{text}'");
                }
            }
        }
    }
}
