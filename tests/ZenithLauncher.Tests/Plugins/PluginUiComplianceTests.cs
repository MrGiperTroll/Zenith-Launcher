using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;
using ZenithLauncher.Views.Components;
using ZenithLauncher.Views.Dialogs;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class PluginUiComplianceTests
{
    [AvaloniaFact]
    public async Task UiAndLocalizationCompliance_InstantiatesViewsAndVerifiesAllLocales()
    {
        using var scope = new TempAppDataScope();
        var prevLang = L10n.CurrentLanguage;

        try
        {
            string[] expectedKeys =
            [
                "set_plugins",
                "plugins_beta_tag",
                "plugins_subtitle",
                "plugins_install_btn",
                "plugins_open_folder_btn",
                "plugins_reload_btn",
                "plugins_beta_warning",
                "plugins_empty_title",
                "plugins_empty_desc",
                "plugins_settings_btn",
                "plugins_trust_enable_btn",
                "plugins_status_loaded",
                "plugins_status_disabled",
                "plugins_status_untrusted",
                "plugins_status_error",
                "plugins_trust_title",
                "plugins_trust_warning",
                "plugins_trust_changed_note",
                "plugins_trust_confirm_btn",
                "plugins_pick_file_title",
                "plugins_unsupported_file",
                "plugins_installed_toast",
                "plugins_removed_toast",
                "plugins_launch_cancelled",
                "plugins_launch_cancelled_reason",
                "perm_fs_instances_title",
                "perm_fs_instances_desc",
                "perm_fs_full_title",
                "perm_fs_full_desc",
                "perm_network_title",
                "perm_network_desc",
                "perm_jvm_advanced_title",
                "perm_jvm_advanced_desc",
                "perm_accounts_manage_title",
                "perm_accounts_manage_desc",
                "perm_unknown_desc",
                "audit_allowed",
                "audit_denied",
                "audit_filtered",
                "audit_error",
                "plugins_trust_perms_header",
                "plugins_trust_base_only",
                "plugins_trust_new_perms_note",
                "plugins_perms_section",
                "plugins_audit_section",
                "plugins_audit_toggle",
                "plugins_trust_dll_warning",
                "plugins_search_placeholder",
                "plugins_filter_all",
                "plugins_filter_enabled",
                "plugins_filter_js",
                "plugins_filter_dotnet",
                "plugins_no_matches_title",
                "plugins_reset_filters_btn",
                "plugins_tab_settings",
                "plugins_tab_permissions",
                "plugins_tab_audit",
                "plugins_no_settings_desc",
                "plugins_perms_none_js",
                "plugins_perms_dotnet_full",
                "plugins_audit_clear",
                "plugins_audit_empty",
                "plugins_installed_batch_toast",
                "plugins_enable_to_run_action",
                "plugins_install_short",
                "plugins_install_plugin_cta",
                "plugins_empty_hint_simple",
                "plugins_trust_confirm_short",
                "plugins_details_audit_menu",
                "plugins_delete_btn",
                "plugins_details_runtime",
                "plugins_details_file",
                "plugins_details_hash",
                "plugins_trust_tech_details",
                "plugins_trust_raw_perms"
            ];

            var locales = new Dictionary<string, Dictionary<string, string>>
            {
                ["en"] = Services.Localization.Locales.LocaleEn.Strings,
                ["ru"] = Services.Localization.Locales.LocaleRu.Strings,
                ["uk"] = Services.Localization.Locales.LocaleUk.Strings,
                ["de"] = Services.Localization.Locales.LocaleDe.Strings,
                ["fr"] = Services.Localization.Locales.LocaleFr.Strings,
                ["tr"] = Services.Localization.Locales.LocaleTr.Strings,
                ["es"] = Services.Localization.Locales.LocaleEs.Strings,
                ["pt-BR"] = Services.Localization.Locales.LocalePtBr.Strings,
                ["pl"] = Services.Localization.Locales.LocalePl.Strings,
            };

            foreach (var (code, dict) in locales)
            {
                foreach (var key in expectedKeys)
                {
                    Assert.True(dict.TryGetValue(key, out var val), $"Missing key '{key}' in '{code}'.");
                    Assert.False(string.IsNullOrWhiteSpace(val), $"Empty key '{key}' in '{code}'.");
                }
            }

            L10n.ApplyDisplay("English");
            var mainVm = new MainWindowViewModel(new FakeLaunchService(), new InstanceService(), new FakeAccountService(), initializeDiscordRpc: false);
            using var _ = mainVm.PluginsManager;

            Assert.False(mainVm.HasPluginProfileActions);
            Assert.Empty(mainVm.PluginProfileActions);

            var settingsView = new LauncherSettingsView { DataContext = mainVm.LauncherSettingsVm };
            var gridControl = new InstanceGridControl { DataContext = mainVm };
            var modalsHost = new ModalsHostControl { DataContext = mainVm };
            var sidebarNav = new SidebarNavigationControl { DataContext = mainVm };
            Assert.NotNull(settingsView);
            Assert.NotNull(gridControl);
            Assert.NotNull(modalsHost);
            Assert.NotNull(sidebarNav);

            mainVm.NavigateToSettings();
            mainVm.LauncherSettingsVm.SwitchSettingsTab("Plugins");
            Assert.True(mainVm.LauncherSettingsVm.IsSettingsTabPlugins);
            Assert.Equal("Settings:Plugins", mainVm.CurrentWeatherContextKey);

            // Trust modal cancel flow cleans up completion task safely
            mainVm.PluginsManager.TrustConfirmationHandler = req =>
            {
                mainVm.CancelPluginTrustCommand.Execute(null);
                return Task.FromResult(false);
            };
            var tmpJs = Path.Combine(scope.Dir, "cancel-check.js");
            await File.WriteAllTextAsync(tmpJs, "export const manifest = { id: \"cancel-check\", name: \"Cancel Check\" };");
            Assert.False(await mainVm.PluginsManager.InstallFromFileAsync(tmpJs));

            // Enforce ZERO hardcoded StaticResource *Brush across modified AXAML files
            var projDir = FindZenithLauncherProjectDir();
            var axamlFiles = new[]
            {
                Path.Combine(projDir, "App.axaml"),
                Path.Combine(projDir, "Views", "MainWindow.axaml"),
                Path.Combine(projDir, "Views", "Components", "SidebarNavigationControl.axaml"),
                Path.Combine(projDir, "Views", "Components", "InstanceGridControl.axaml"),
                Path.Combine(projDir, "Views", "EditInstanceView.axaml"),
                Path.Combine(projDir, "Views", "FileListView.axaml"),
                Path.Combine(projDir, "Views", "LauncherSettingsView.axaml"),
                Path.Combine(projDir, "Views", "CreateProfileView.axaml"),
                Path.Combine(projDir, "Views", "Dialogs", "ModalsHostControl.axaml")
            };

            var staticBrushRegex = new Regex(@"\{StaticResource\s+[^}]*Brush(?<!Converter)\}", RegexOptions.CultureInvariant);
            foreach (var file in axamlFiles)
            {
                var content = await File.ReadAllTextAsync(file);
                Assert.False(staticBrushRegex.IsMatch(content), $"Found forbidden StaticResource Brush in {Path.GetFileName(file)}");
            }
        }
        finally
        {
            var restoreDisplay = prevLang switch
            {
                "ru" => "Русский",
                "uk" => "Українська",
                "de" => "Deutsch",
                "fr" => "Français",
                "tr" => "Türkçe",
                _ => "English"
            };
            L10n.ApplyDisplay(restoreDisplay);
        }
    }

    [AvaloniaFact]
    public void SubmenuPopupStyleAndMotion_MatchesContextMenuAndRespectsAnimationsSetting()
    {
        using var scope = new TempAppDataScope();
        var prevEnabled = ZenithMotion.IsEnabled;

        try
        {
            var hostBorder = new Border { Width = 200, Height = 100 };
            var childItem = new MenuItem { Header = "Modrinth" };
            var submenuParent = new MenuItem { Header = "Export" };
            submenuParent.Items.Add(childItem);

            var contextMenu = new ContextMenu();
            contextMenu.Items.Add(submenuParent);
            hostBorder.ContextMenu = contextMenu;

            var window = new Window
            {
                Width = 400,
                Height = 300,
                Content = hostBorder
            };
            window.Show();

            contextMenu.Open(hostBorder);
            Assert.False(ZenithMotion.GetRevealOnAttach(contextMenu));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            submenuParent.ApplyTemplate();
            submenuParent.IsSubMenuOpen = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var popup = Avalonia.Controls.Templates.TemplateExtensions.GetTemplateDescendants(submenuParent)
                .OfType<Avalonia.Controls.Primitives.Popup>()
                .FirstOrDefault(p => p.Name == "PART_Popup");

            Assert.NotNull(popup);
            Assert.True(popup!.HorizontalOffset > 0, $"HorizontalOffset={popup.HorizontalOffset}, Motion={ZenithMotion.GetSubmenuPopupMotion(popup)}, ChildType={popup.Child?.GetType().Name}");
            Assert.True(ZenithMotion.GetSubmenuPopupMotion(popup));

            var popupBorder = popup.Child as Border;
            Assert.NotNull(popupBorder);
            Assert.Equal(new CornerRadius(10), popupBorder!.CornerRadius);
            Assert.NotNull(popupBorder.Background);
            Assert.NotNull(popupBorder.BorderBrush);

            if (Application.Current?.Resources.TryGetValue("CardAltBrush", out var expectedBg) == true &&
                expectedBg is ISolidColorBrush expectedSolid &&
                popupBorder.Background is ISolidColorBrush actualSolid)
            {
                Assert.Equal(expectedSolid.Color, actualSolid.Color);
            }

            // Animations disabled -> opens instantaneously at full opacity
            ZenithMotion.SetEnabled(false);
            submenuParent.IsSubMenuOpen = false;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            submenuParent.IsSubMenuOpen = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(1.0, popupBorder.Opacity);

            contextMenu.Close();
            window.Close();
        }
        finally
        {
            ZenithMotion.SetEnabled(prevEnabled);
        }
    }

    [AvaloniaFact]
    public void ZenithMotion_ExpandOpenAndChevronExpandedBehaveDeterministically()
    {
        // Detail animations are a separate user preference now (off in restrained).
        // Exercise the animated path explicitly, without depending on prior global state.
        bool prevSystem = ZenithMotion.IsSystemMotionAllowed;
        ZenithMotion.SetSystemMotionAllowed(true);
        bool prevEnabled = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(true);
        bool pages = ZenithMotion.IsCategoryEnabled(MotionCategory.PageAndCatalog);
        bool tabs = ZenithMotion.IsCategoryEnabled(MotionCategory.InternalTabs);
        bool modals = ZenithMotion.IsCategoryEnabled(MotionCategory.Modals);
        bool sidebars = ZenithMotion.IsCategoryEnabled(MotionCategory.Sidebars);
        bool popups = ZenithMotion.IsCategoryEnabled(MotionCategory.Popups);
        bool dropdowns = ZenithMotion.IsCategoryEnabled(MotionCategory.Dropdowns);
        bool catalog = ZenithMotion.IsCategoryEnabled(MotionCategory.Catalog);
        bool startup = ZenithMotion.IsCategoryEnabled(MotionCategory.Startup);
        bool details = ZenithMotion.IsCategoryEnabled(MotionCategory.DetailEffects);
        bool scrolling = ZenithMotion.IsSmoothScrollEnabled;
        var tuning = ZenithMotion.CurrentTuning;
        void ConfigureDetails(bool enabled, bool master = true) =>
            ZenithMotion.Configure(master, pages, tabs, modals, sidebars, popups,
                scrolling, startup, catalog, enabled, tuning, dropdowns);

        try
        {
            ConfigureDetails(true);

            var chevron = new Avalonia.Controls.Shapes.Path { Width = 10, Height = 6 };
            ZenithMotion.SetChevronExpandedAngle(chevron, 90.0);

            var nestedChild = new Border { Height = 40, IsVisible = false };
            ZenithMotion.SetExpandOpen(nestedChild, false);

            var contentPanel = new StackPanel
            {
                Width = 240,
                Children =
                {
                    new Border { Height = 60 },
                    nestedChild
                }
            };
            ZenithMotion.SetExpandOpen(contentPanel, false);

            var host = new StackPanel { Children = { chevron, contentPanel } };
            var window = new Window { Width = 320, Height = 320, Content = host };
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.False(contentPanel.IsVisible);
            Assert.False(nestedChild.IsVisible);

            ZenithMotion.SetExpandOpen(contentPanel, true);
            ZenithMotion.SetChevronExpanded(chevron, true);
            Assert.True(contentPanel.IsVisible);
            Assert.True(contentPanel.ClipToBounds);

            ConfigureDetails(false);
            Assert.True(ZenithMotion.IsEnabled);
            Assert.True(contentPanel.IsVisible);
            Assert.False(contentPanel.ClipToBounds);
            Assert.True(double.IsPositiveInfinity(contentPanel.MaxHeight));
            Assert.Equal(1.0, contentPanel.Opacity);
            ZenithMotion.SetEnabled(false);
            Assert.True(contentPanel.IsVisible);
            Assert.False(contentPanel.ClipToBounds);
            Assert.True(double.IsPositiveInfinity(contentPanel.MaxHeight));
            Assert.Equal(1.0, contentPanel.Opacity);
            var rot = Assert.IsType<RotateTransform>(chevron.RenderTransform);
            Assert.Equal(90.0, rot.Angle, 2);

            ZenithMotion.SetExpandOpen(nestedChild, true);
            Assert.True(nestedChild.IsVisible);
            Assert.True(double.IsPositiveInfinity(nestedChild.MaxHeight));
            Assert.True(double.IsPositiveInfinity(contentPanel.MaxHeight));

            ZenithMotion.SetExpandOpen(contentPanel, false);
            ZenithMotion.SetChevronExpanded(chevron, false);
            Assert.False(contentPanel.IsVisible);
            Assert.False(contentPanel.ClipToBounds);
            Assert.True(double.IsPositiveInfinity(contentPanel.MaxHeight));
            Assert.Equal(0.0, rot.Angle, 2);

            window.Close();
        }
        finally
        {
            ConfigureDetails(details, prevEnabled);
            ZenithMotion.SetSystemMotionAllowed(prevSystem);
        }
    }

    [AvaloniaFact]
    public void PluginsUiPolish_CompactExpandOpenChevronAndSubmenuPanelMotionWorkCleanly()
    {
        bool prevMotion = ZenithMotion.IsEnabled;
        try
        {
            ZenithMotion.SetEnabled(true);

            var emptyJsVm = new PluginEntryViewModel(
                new PluginManifest { Id = "js-polish", Name = "JS", RuntimeKind = PluginRuntimeKind.Js },
                (_, _) => Task.FromResult(true),
                _ => { });
            Assert.False(emptyJsVm.CanExpandSettings);

            emptyJsVm.LastError = "Runtime init warning";
            Assert.True(emptyJsVm.CanExpandSettings);

            var dllVm = new PluginEntryViewModel(
                new PluginManifest { Id = "dll-polish", Name = ".NET", RuntimeKind = PluginRuntimeKind.ManagedDll },
                (_, _) => Task.FromResult(true),
                _ => { });
            Assert.False(dllVm.IsJsPlugin);
            Assert.True(dllVm.IsManagedDll);

            var submenuPanel = new Border { Width = 210, Height = 160, IsVisible = false };
            ZenithMotion.SetCategory(submenuPanel, MotionCategory.Popups);
            ZenithMotion.SetSubmenuPanelOpen(submenuPanel, false);

            var expandContent = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { submenuPanel } };
            var expandBorder = new Border { Margin = new Thickness(0), Child = expandContent };
            ZenithMotion.SetExpandOpen(expandBorder, false);

            var window = new Window { Width = 360, Height = 360, Content = expandBorder };
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.False(expandBorder.IsVisible);
            Assert.False(submenuPanel.IsVisible);

            ZenithMotion.SetEnabled(false);
            ZenithMotion.SetExpandOpen(expandBorder, true);
            Assert.True(expandBorder.IsVisible);
            Assert.True(double.IsPositiveInfinity(expandBorder.MaxHeight));

            ZenithMotion.SetSubmenuPanelOpen(submenuPanel, true);
            Assert.True(submenuPanel.IsVisible);
            Assert.Equal(1.0, submenuPanel.Opacity);
            ZenithMotion.SetSubmenuPanelOpen(submenuPanel, false);
            Assert.False(submenuPanel.IsVisible);

            ZenithMotion.SetEnabled(true);
            ZenithMotion.SetSubmenuPanelOpen(submenuPanel, true);
            Assert.True(submenuPanel.IsVisible);
            ZenithMotion.SetSubmenuPanelOpen(submenuPanel, false);

            ZenithMotion.SetEnabled(false);
            ZenithMotion.SetExpandOpen(expandBorder, false);
            Assert.False(expandBorder.IsVisible);
            Assert.True(double.IsPositiveInfinity(expandBorder.MaxHeight));

            window.Close();
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
        }
    }

    [Fact]
    public void AllSixLocales_HaveFullParityAndValidPluginAndSnowTranslations()
    {
        var locales = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
        {
            ["en"] = Services.Localization.Locales.LocaleEn.Strings,
            ["ru"] = Services.Localization.Locales.LocaleRu.Strings,
            ["uk"] = Services.Localization.Locales.LocaleUk.Strings,
            ["de"] = Services.Localization.Locales.LocaleDe.Strings,
            ["fr"] = Services.Localization.Locales.LocaleFr.Strings,
            ["tr"] = Services.Localization.Locales.LocaleTr.Strings,
            ["es"] = Services.Localization.Locales.LocaleEs.Strings,
            ["pt-BR"] = Services.Localization.Locales.LocalePtBr.Strings,
            ["pl"] = Services.Localization.Locales.LocalePl.Strings
        };

        var baselineKeys = locales["en"].Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(baselineKeys);

        var criticalKeys = baselineKeys
            .Where(k =>
                k == "set_plugins" ||
                k == "particles_snow_height" ||
                k == "particles_snow_height_hint" ||
                k.StartsWith("plugins_", StringComparison.Ordinal) ||
                k.StartsWith("perm_", StringComparison.Ordinal) ||
                k.StartsWith("audit_", StringComparison.Ordinal))
            .ToArray();

        Assert.Contains("particles_snow_height", criticalKeys);
        Assert.Contains("particles_snow_height_hint", criticalKeys);
        Assert.Contains("plugins_trust_enable_btn", criticalKeys);

        foreach (var (code, dict) in locales)
        {
            var missing = baselineKeys.Except(dict.Keys, StringComparer.Ordinal).ToArray();
            var extra = dict.Keys.Except(baselineKeys, StringComparer.Ordinal).ToArray();
            Assert.True(missing.Length == 0, $"Locale '{code}' is missing keys: {string.Join(", ", missing)}");
            Assert.True(extra.Length == 0, $"Locale '{code}' has extra keys: {string.Join(", ", extra)}");

            foreach (var key in criticalKeys)
            {
                Assert.True(dict.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val),
                    $"Locale '{code}' has blank value for '{key}'.");
            }
        }
    }
}
