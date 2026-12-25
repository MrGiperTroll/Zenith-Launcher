using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;
using ZenithLauncher.Views.Components;

namespace ZenithLauncher.Tests;

public class LiveThemeTests
{
    [AvaloniaFact]
    public void FirstRun_UsesLiveSecondaryTextAndKeepsBothActionsKeyboardAccessible()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);
        var grid = new InstanceGridControl { DataContext = vm };
        var window = new Window { Width = 740, Height = 520, Content = grid };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var hint = grid.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == L10n.T("mw_no_profiles_hint"));
            Assert.True(hint.IsEffectivelyVisible);
            foreach (var command in new System.Windows.Input.ICommand[] { vm.ImportInstancesCommand, vm.OpenNewInstanceDialogCommand })
            {
                var action = grid.GetVisualDescendants().OfType<Button>().Single(b => b.Command == command);
                Assert.True(action.Focus(Avalonia.Input.NavigationMethod.Tab));
                Assert.True(action.IsFocused);
            }

            void VerifyPalette(LauncherConfigData cfg, ThemeVariant expected)
            {
                ZenithTheme.Apply(cfg);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(expected, window.ActualThemeVariant);
                var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(hint.Foreground).Color;
                foreach (var key in new[] { "BgBrush", "SidebarBgBrush", "CardBrush", "FieldBrush", "ChipBrush", "RowHoverBrush" })
                {
                    var background = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources[key]).Color;
                    var a = Luminance(foreground) + 0.05;
                    var b = Luminance(background) + 0.05;
                    Assert.True(Math.Max(a, b) / Math.Min(a, b) >= 4.5, $"{expected} secondary on {key}");
                }
            }

            VerifyPalette(new LauncherConfigData(), ThemeVariant.Dark);
            VerifyPalette(new LauncherConfigData { ThemeMode = "Light" }, ThemeVariant.Light);
            var custom = new LauncherConfigData { ThemeSubTab = "Advanced", BgColor = "#FFF8EF", TextSecondaryColor = "#504632" };
            VerifyPalette(custom, ThemeVariant.Light);
            Assert.Equal(Color.Parse(custom.TextSecondaryColor), Assert.IsAssignableFrom<ISolidColorBrush>(hint.Foreground).Color);
            VerifyPalette(new LauncherConfigData(), ThemeVariant.Dark);
        }
        finally
        {
            window.Close();
            ZenithTheme.Apply(new LauncherConfigData());
        }
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value) => value <= 10 ? value / 3294.6 : Math.Pow((value / 255d + 0.055) / 1.055, 2.4);
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    [AvaloniaFact]
    public void SwitchingThemeAndAccent_UpdatesVisualTreeImmediately_WithoutRestartPrompt()
    {
        using var scope = new TempAppDataScope();
        var initialCfg = new LauncherConfigData
        {
            AccentColor = "#8B5CF6",
            SimpleAccentColor = "#8B5CF6"
        };
        ZenithTheme.Apply(initialCfg);

        var instanceService = new InstanceService();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), instanceService, new FakeAccountService(), initializeDiscordRpc: false);
        bool prevMotion = ZenithLauncher.UI.Animations.ZenithMotion.IsEnabled;
        ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(false);
        var themeVm = mainVm.ThemeSettingsVm;
        var settingsVm = mainVm.LauncherSettingsVm;
        var detailsVm = mainVm.ModpacksBrowser;

        var themeView = new ThemeSettingsView { DataContext = themeVm };
        var detailsView = new ProjectDetailsView { DataContext = detailsVm };

        var hostPanel = new StackPanel();
        hostPanel.Children.Add(themeView);
        hostPanel.Children.Add(detailsView);

        var window = new Window
        {
            Width = 1100,
            Height = 900,
            Content = new ScrollViewer { Content = hostPanel }
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var themeApplyBtn = themeView.GetVisualDescendants()
                .OfType<Button>()
                .First(b => b.Classes.Contains("primaryBtn"));
            var detailsAuthorBtn = detailsView.GetVisualDescendants()
                .OfType<Button>()
                .First(b => b.Classes.Contains("inlineLinkBtn"));
            var detailsIconChip = detailsView.GetVisualDescendants()
                .OfType<Border>()
                .First(b => Math.Abs(b.Width - 56) < 0.1 && Math.Abs(b.Height - 56) < 0.1);
            var initialThemeColor = Assert.IsType<ISolidColorBrush>(themeApplyBtn.Background, exactMatch: false).Color;
            var initialDetailsColor = Assert.IsType<ISolidColorBrush>(detailsAuthorBtn.Foreground, exactMatch: false).Color;
            var initialChipColor = Assert.IsType<ISolidColorBrush>(detailsIconChip.Background, exactMatch: false).Color;

            Assert.Equal(Color.Parse("#8B5CF6"), initialThemeColor);
            Assert.Equal(Color.Parse("#8B5CF6"), initialDetailsColor);

            // 1. Switch theme via ThemeSettingsViewModel.RequestApplyThemeCommand (Emerald #10B981)
            themeVm.RequestApplyThemeCommand.Execute("#10B981");
            Dispatcher.UIThread.RunJobs();

            var emeraldThemeColor = Assert.IsType<ISolidColorBrush>(themeApplyBtn.Background, exactMatch: false).Color;
            var emeraldDetailsColor = Assert.IsType<ISolidColorBrush>(detailsAuthorBtn.Foreground, exactMatch: false).Color;

            Assert.Equal(Color.Parse("#10B981"), emeraldThemeColor);
            Assert.Equal(Color.Parse("#10B981"), emeraldDetailsColor);

            // 2. Switch theme card via LauncherSettingsViewModel.SelectThemeCardCommand ("cobalt" -> #3B82F6)
            settingsVm.SelectThemeCardCommand.Execute("cobalt");
            Dispatcher.UIThread.RunJobs();

            var cobaltCard = settingsVm.ThemeCards.Single(c => c.Id == "cobalt");
            Assert.True(cobaltCard.IsSelected);
            Assert.Equal("cobalt", settingsVm.SelectedThemeCardId);

            var cobaltThemeColor = Assert.IsType<ISolidColorBrush>(themeApplyBtn.Background, exactMatch: false).Color;
            var cobaltDetailsColor = Assert.IsType<ISolidColorBrush>(detailsAuthorBtn.Foreground, exactMatch: false).Color;

            Assert.Equal(Color.Parse(cobaltCard.AccentHex), cobaltThemeColor);
            Assert.Equal(Color.Parse(cobaltCard.AccentHex), cobaltDetailsColor);
            Assert.NotEqual(emeraldThemeColor, cobaltThemeColor);

            // 3. Switch custom surface palette in Advanced mode & apply live without restart
            themeVm.SwitchThemeSubTabCommand.Execute("Advanced");
            themeVm.BgHex = "#1A1229";
            themeVm.CardHex = "#241938";
            themeVm.RequestApplyThemeCommand.Execute("#EC4899");
            Dispatcher.UIThread.RunJobs();

            var updatedChipColor = Assert.IsType<ISolidColorBrush>(detailsIconChip.Background, exactMatch: false).Color;
            var advancedAccentColor = Assert.IsType<ISolidColorBrush>(detailsAuthorBtn.Foreground, exactMatch: false).Color;
            Assert.Equal(Color.Parse("#EC4899"), advancedAccentColor);
            Assert.NotEqual(initialChipColor, updatedChipColor);
        }
        finally
        {
            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(prevMotion);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void MaterialYou_DerivesSeedTintedSurfaces_KeepsAaContrast_AndRestoresNeutralWhenDisabled()
    {
        using var scope = new TempAppDataScope();
        try
        {
            var seeds = new[] { "#8B5CF6", "#3B82F6", "#06B6D4", "#EAB308", "#FB923C", "#E11D48", "#EC4899", "#FFFFFF" };
            var surfaceKeys = new[] { "BgBrush", "SidebarBgBrush", "CardBrush", "FieldBrush", "ChipBrush", "RowHoverBrush" };

            foreach (var mode in new[] { "Dark", "Light" })
            {
                foreach (var seed in seeds)
                {
                    var cfg = new LauncherConfigData
                    {
                        AccentColor = seed,
                        SimpleAccentColor = seed,
                        ThemeMode = mode,
                        MaterialYouEnabled = true
                    };
                    ZenithTheme.Apply(cfg);
                    Dispatcher.UIThread.RunJobs();

                    var textPrimary = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["TextPrimaryBrush"]).Color;
                    var textSecondary = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["TextSecondaryBrush"]).Color;
                    var accent = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["AccentBrush"]).Color;
                    var onAccent = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["OnAccentBrush"]).Color;
                    var card = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["CardBrush"]).Color;
                    var borderDark = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["BorderDarkBrush"]).Color;

                    Assert.True(Contrast(onAccent, accent) >= 4.5, $"{mode} {seed} OnAccent on Accent: {Contrast(onAccent, accent):F2}");
                    // Dividers stay subtle in Material 3 (no harsh chalk lines against cards).
                    Assert.True(Contrast(borderDark, card) <= 1.35, $"{mode} {seed} BorderDark too harsh on Card: {Contrast(borderDark, card):F2}");

                    foreach (var key in surfaceKeys)
                    {
                        var bg = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources[key]).Color;
                        var pRatio = Contrast(textPrimary, bg);
                        var sRatio = Contrast(textSecondary, bg);
                        Assert.True(pRatio >= 4.5, $"{mode} {seed} TextPrimary on {key}: {pRatio:F2}");
                        Assert.True(sRatio >= 4.5, $"{mode} {seed} TextSecondary on {key}: {sRatio:F2}");
                    }
                }
            }

            // Different chromatic accents must produce distinct tonal surfaces and borders in Material You mode.
            ZenithTheme.Apply(new LauncherConfigData { AccentColor = "#3B82F6", ThemeMode = "Dark", MaterialYouEnabled = true });
            var cobaltBg = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["BgBrush"]).Color;
            var cobaltBorder = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["BorderStrongBrush"]).Color;

            ZenithTheme.Apply(new LauncherConfigData { AccentColor = "#E11D48", ThemeMode = "Dark", MaterialYouEnabled = true });
            var crimsonBg = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["BgBrush"]).Color;
            var crimsonBorder = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["BorderStrongBrush"]).Color;

            Assert.NotEqual(cobaltBg, crimsonBg);
            Assert.NotEqual(cobaltBorder, crimsonBorder);

            // Live toggle through LauncherSettingsViewModel updates immediately and reverts cleanly to neutral graphite.
            using var instances = new InstanceService();
            using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);
            vm.LauncherSettingsVm.SelectThemeCardCommand.Execute("mint");
            vm.LauncherSettingsVm.MaterialYouEnabled = true;
            Dispatcher.UIThread.RunJobs();
            var mintTonalBg = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["BgBrush"]).Color;
            Assert.NotEqual(Color.Parse("#131416"), mintTonalBg);

            vm.LauncherSettingsVm.MaterialYouEnabled = false;
            Dispatcher.UIThread.RunJobs();
            var neutralBg = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["BgBrush"]).Color;
            Assert.Equal(Color.Parse("#131416"), neutralBg);
        }
        finally
        {
            ZenithTheme.Apply(new LauncherConfigData());
        }
    }

    private static double Contrast(Color fg, Color bg)
    {
        var a = Luminance(fg) + 0.05;
        var b = Luminance(bg) + 0.05;
        return Math.Max(a, b) / Math.Min(a, b);
    }
}
