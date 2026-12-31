using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels.Pages;
using ZenithLauncher.Views.Settings;

namespace ZenithLauncher.Tests;

public class MotionSettingsTests
{
    [AvaloniaFact]
    public void DisclosureChevronAlignsWithMasterToggleAndRetainsKeyboardAction()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: false);
        using var scope = new TempAppDataScope();
        var vm = new LauncherSettingsViewModel(new ThemeSettingsViewModel());
        var view = new SettingsMotionCard { DataContext = vm };
        var window = new Window { Width = 800, Height = 650, Content = new ScrollViewer { Content = view } };
        try
        {
            vm.IsAnimationDetailsExpanded = false;
            window.Show();
            var button = view.FindControl<Button>("MotionDisclosureButton")!;
            var chevron = view.FindControl<Avalonia.Controls.Shapes.Path>("MotionDisclosureChevron")!;
            var toggle = view.FindControl<ToggleSwitch>("MasterAnimationSwitch")!;
            foreach (double width in new[] { 800.0, 482.0 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var c = chevron.TranslatePoint(new Point(chevron.Bounds.Width / 2, chevron.Bounds.Height / 2), view)!.Value.X;
                var t = toggle.TranslatePoint(new Point(0, 0), view)!.Value.X;
                Assert.InRange(c, t - 2, t + toggle.Bounds.Width + 2);
                Assert.False(chevron.IsHitTestVisible);
                Assert.True(c > view.Bounds.Width - 65);
            }
            Assert.True(button.Focus());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsAnimationDetailsExpanded);
        }
        finally { window.Close(); vm.ResetMotionSettingsCommand.Execute(null); }
    }

    [AvaloniaFact]
    public void PresetsApplyAtomicallyAndIndependentChoicesRoundTrip()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        using var scope = new TempAppDataScope();
        var vm = new LauncherSettingsViewModel(new ThemeSettingsViewModel());
        var saves = 0;
        vm.SaveConfigRequested = () => saves++;
        try
        {
            vm.LoadFromConfig(new LauncherConfigData());
            Assert.True(vm.IsMotionPresetRestrained);
            Assert.Equal(0, saves);
            Assert.True(vm.UiAnimDropdownsEnabled);

            vm.ApplyMotionPresetCommand.Execute("expressive");
            Assert.True(vm.IsMotionPresetExpressive);
            Assert.Equal(1, saves);
            Assert.True(vm.UiAnimDetailEffectsEnabled);
            Assert.True(vm.UiAnimPopupsEnabled);

            vm.NavigationSpeed = 125;
            vm.CatalogSpeed = 90;
            vm.NavigationInertia = 0;
            vm.CatalogInertia = 140;
            vm.FeedbackSpeed = 155;
            vm.ScrollSpeed = 39;
            vm.UiAnimCatalogEnabled = false;
            vm.UiAnimDropdownsEnabled = false;
            Assert.True(vm.IsMotionPresetCustom);
            Assert.True(ZenithMotion.IsCategoryEnabled(MotionCategory.PageAndCatalog));
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Catalog));
            Assert.Equal(150, vm.FeedbackSpeed);
            Assert.Equal(70, vm.ScrollSpeed);

            var cfg = new LauncherConfigData();
            vm.ApplyToConfig(cfg);
            Assert.Equal(new MotionTuning
            {
                NavigationSpeed = 125, CatalogSpeed = 90, NavigationInertia = 0, CatalogInertia = 140,
                FeedbackSpeed = 150, ScrollSpeed = 70
            }, cfg.MotionTuning);
            Assert.False(cfg.UiAnimCatalogEnabled);
            Assert.False(cfg.UiAnimDropdownsEnabled);
            Assert.True(cfg.UiAnimDetailEffectsEnabled);
            vm.ResetMotionSettingsCommand.Execute(null);
            vm.LoadFromConfig(cfg);
            Assert.Equal(125, vm.NavigationSpeed);
            Assert.Equal(90, vm.CatalogSpeed);
            Assert.Equal(0, vm.NavigationInertia);
            Assert.Equal(140, vm.CatalogInertia);
            Assert.False(vm.UiAnimCatalogEnabled);
            Assert.True(vm.IsMotionPresetCustom);

            var beforeReduced = saves;
            vm.ApplyMotionPresetCommand.Execute("reduced");
            Assert.Equal(beforeReduced + 1, saves);
            Assert.True(vm.IsMotionPresetReduced);
            Assert.False(ZenithMotion.IsSmoothScrollEnabled);
            Assert.False(vm.IsNavigationTuningEnabled);
            Assert.True(vm.SmoothScrollEnabled);
            Assert.Equal(90, vm.CatalogSpeed);
            Assert.False(vm.UiAnimCatalogEnabled);
            vm.UiAnimationsEnabled = true;
            Assert.True(vm.IsNavigationTuningEnabled);
            Assert.False(vm.IsCatalogTuningEnabled);
            Assert.True(vm.SmoothScrollEnabled);
            vm.ResetMotionSettingsCommand.Execute(null);
            Assert.True(vm.IsMotionPresetRestrained);
        }
        finally { vm.ResetMotionSettingsCommand.Execute(null); }
    }

    [AvaloniaFact]
    public void SlidersAndTogglesUseSelectedCategoryAndWorkWithKeyboard()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        using var scope = new TempAppDataScope();
        var vm = new LauncherSettingsViewModel(new ThemeSettingsViewModel());
        vm.ResetMotionSettingsCommand.Execute(null);
        vm.IsAnimationDetailsExpanded = true;
        var view = new SettingsMotionCard { DataContext = vm };
        var window = new Window { Width = 720, Height = 880, Content = new ScrollViewer { Content = view } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var navSpeed = view.FindControl<Slider>("NavigationSpeedSlider")!;
            var catalogSpeed = view.FindControl<Slider>("CatalogSpeedSlider")!;
            Assert.True(navSpeed.Focus());
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.NavigationSpeed > 100);
            Assert.Equal(100, vm.CatalogSpeed);

            // Distinct categories and actual VM bindings, not only a visible value.
            catalogSpeed.Value = 125;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(125, vm.CatalogSpeed);
            Assert.True(vm.IsMotionPresetCustom);
            view.FindControl<ToggleSwitch>("CatalogAnimationSwitch")!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.UiAnimCatalogEnabled);
            Assert.False(catalogSpeed.IsEffectivelyEnabled);
            Assert.True(navSpeed.IsEffectivelyEnabled);
            Assert.True(vm.UiAnimDropdownsEnabled);
            view.FindControl<ToggleSwitch>("DropdownAnimationSwitch")!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.UiAnimDropdownsEnabled);
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Dropdowns));

            var presetSelector = view.FindControl<ComboBox>("MotionPresetDropdown")!;
            Assert.Contains("darkCombo", presetSelector.Classes);
            Assert.Equal("custom", Assert.IsType<MotionPresetOption>(presetSelector.SelectedItem).Id);
            Assert.True(presetSelector.Focus());
            presetSelector.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            var balanced = Assert.IsType<ComboBoxItem>(presetSelector.ContainerFromIndex(1));
            Assert.True(balanced.Focus());
            var popupRoot = TopLevel.GetTopLevel(balanced)!;
            popupRoot.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            popupRoot.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsMotionPresetBalanced);
            Assert.True(vm.UiAnimDropdownsEnabled);
            Assert.True(ZenithMotion.IsCategoryEnabled(MotionCategory.Dropdowns));
            Assert.False(presetSelector.IsDropDownOpen);
            Assert.Equal("balanced", Assert.IsType<MotionPresetOption>(presetSelector.SelectedItem).Id);
            catalogSpeed.Value = 125;
            Dispatcher.UIThread.RunJobs();

            vm.UiAnimationsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(navSpeed.IsEffectivelyEnabled);
            Assert.False(view.FindControl<Slider>("ScrollSpeedSlider")!.IsEffectivelyEnabled);
            Assert.False(view.FindControl<ToggleSwitch>("SmoothScrollSwitch")!.IsEffectivelyEnabled);
            Assert.False(view.FindControl<ToggleSwitch>("StartupAnimationSwitch")!.IsEffectivelyEnabled);
            vm.UiAnimationsEnabled = true;
            ZenithMotion.SetSystemMotionAllowed(false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsMotionSystemRestricted);
            Assert.False(navSpeed.IsEffectivelyEnabled);
            Assert.False(view.FindControl<Slider>("ScrollSpeedSlider")!.IsEffectivelyEnabled);
            Assert.True(vm.SmoothScrollEnabled);
            Assert.Equal(125, vm.CatalogSpeed);
            ZenithMotion.SetSystemMotionAllowed(true);
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.IsMotionSystemRestricted);
            Assert.True(navSpeed.IsEffectivelyEnabled);
            Assert.True(view.FindControl<Slider>("ScrollSpeedSlider")!.IsEffectivelyEnabled);
        }
        finally
        {
            ZenithMotion.SetSystemMotionAllowed(true);
            window.Close();
            vm.ResetMotionSettingsCommand.Execute(null);
        }
    }

    [AvaloniaFact]
    public void SharedPresetSelectorTracksActualPreferencesAndLocalizedLiveLabels()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        using var scope = new TempAppDataScope();
        var vm = new LauncherSettingsViewModel(new ThemeSettingsViewModel());
        vm.ResetMotionSettingsCommand.Execute(null);
        var previous = L10n.CurrentDisplay;
        L10n.ApplyDisplay("English");
        var view = new SettingsMotionCard { DataContext = vm };
        var window = new Window { Width = 640, Height = 520, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var selector = view.FindControl<ComboBox>("MotionPresetDropdown")!;
            var items = vm.MotionPresetOptions;
            Assert.Same(items, selector.ItemsSource);
            Assert.Equal(5, items.Count);
            Assert.Equal("restrained", Assert.IsType<MotionPresetOption>(selector.SelectedItem).Id);
            Assert.False(items[^1].IsSelectable);
            Assert.Contains("darkCombo", selector.Classes);
            selector.ApplyTemplate();
            var popup = TemplateExtensions.GetTemplateDescendants(selector).OfType<Popup>()
                .Single(p => p.Name == "PART_Popup");
            Assert.True(ZenithMotion.GetDropdownPopupMotion(popup));

            vm.NavigationSpeed = 105;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(5, items.Count);
            Assert.Equal("custom", Assert.IsType<MotionPresetOption>(selector.SelectedItem).Id);
            var custom = Assert.IsType<MotionPresetOption>(selector.SelectedItem);
            Assert.Equal("Custom", custom.Label);
            Assert.True(custom.IsSelectable);
            L10n.ApplyDisplay("Deutsch");
            Dispatcher.UIThread.RunJobs();
            Assert.Same(custom, selector.SelectedItem);
            Assert.Equal("Individuell", custom.Label);
            Assert.Contains(selector.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == custom.Label);

            // Selecting an actual profile collapses the derived row without
            // changing selection indices or leaving a blank selected value.
            selector.SelectedItem = items.Single(p => p.Id == "expressive");
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsMotionPresetExpressive);
            Assert.Same(items, selector.ItemsSource);
            Assert.Equal(5, items.Count);
            Assert.Equal("expressive", Assert.IsType<MotionPresetOption>(selector.SelectedItem).Id);
            Assert.False(custom.IsSelectable);
            selector.SelectedItem = custom;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("expressive", Assert.IsType<MotionPresetOption>(selector.SelectedItem).Id);
            vm.UiAnimationsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("reduced", Assert.IsType<MotionPresetOption>(selector.SelectedItem).Id);
            selector.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(popup.IsOpen);
            if (selector.ContainerFromIndex(4) is ComboBoxItem customContainer)
            {
                Assert.False(customContainer.IsVisible);
                Assert.False(customContainer.IsEnabled);
            }
            Assert.Equal(1, Assert.IsAssignableFrom<Control>(popup.Child).Opacity);
            selector.IsDropDownOpen = false;
            vm.UiAnimationsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsMotionPresetExpressive);
            Assert.Equal("expressive", Assert.IsType<MotionPresetOption>(selector.SelectedItem).Id);

            vm.ResetMotionSettingsCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("restrained", Assert.IsType<MotionPresetOption>(selector.SelectedItem).Id);
        }
        finally
        {
            window.Close();
            L10n.ApplyDisplay(previous);
            vm.ResetMotionSettingsCommand.Execute(null);
        }
    }


    [AvaloniaFact]
    public void MotionSearchFindsLocalizedControlsAndKeepsAppearanceParentVisible()
    {
        using var scope = new TempAppDataScope();
        var vm = new LauncherSettingsViewModel(new ThemeSettingsViewModel());
        var previous = L10n.CurrentDisplay;
        try
        {
            foreach (var language in new[] { "English", "Русский", "Українська", "Deutsch" })
            {
                L10n.ApplyDisplay(language);
                vm.SettingsSearchQuery = "";
                vm.IsAnimationDetailsExpanded = false;
                vm.SettingsSearchQuery = L10n.T("set_ui_motion_rebound");
                Assert.True(vm.IsSearchMotionVisible);
                Assert.True(vm.IsSearchAppearanceVisible);
                Assert.True(vm.IsAnimationDetailsExpanded);
                foreach (var key in new[] { "set_ui_anim_catalog_switch", "set_ui_anim_scroll_switch", "set_ui_motion_catalog_rebound", "set_ui_anim_dropdowns" })
                {
                    vm.SettingsSearchQuery = L10n.T(key);
                    Assert.True(vm.IsSearchMotionVisible);
                }
            }
            vm.SettingsSearchQuery = "Java";
            Assert.False(vm.IsSearchMotionVisible);
        }
        finally { L10n.ApplyDisplay(previous); }
    }
}
