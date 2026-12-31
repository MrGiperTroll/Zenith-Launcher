using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Settings;
using ZenithLauncher.Views;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Dialogs;

namespace ZenithLauncher.Tests;

public class FirstRunSetupTests
{
    private static MainWindowViewModel Open() =>
        new(new FakeLaunchService(), accountService: new FakeAccountService(), seedBundledPlugins: true);

    [Fact]
    public void DestinationMustBeSeparateAndEmpty()
    {
        using var scope = new TempAppDataScope();
        var source = Directory.CreateDirectory(Path.Combine(scope.Dir, "source")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(scope.Dir, "destination")).FullName;
        Assert.Null(FirstRunDataRoot.ValidateEmptyFolder(source, Path.Combine(source, "nested")));
        Assert.Equal(destination, FirstRunDataRoot.ValidateEmptyFolder(source, destination));
        File.WriteAllText(Path.Combine(destination, "launcher_config.json"), "existing");
        Assert.Null(FirstRunDataRoot.ValidateEmptyFolder(source, destination));
        Assert.Equal("existing", File.ReadAllText(Path.Combine(destination, "launcher_config.json")));
    }

    [AvaloniaFact]
    public void SetupWaitsForStartupAndDoesNotDisableSidebarStyles()
    {
        using var scope = new TempAppDataScope();
        using var vm = Open();
        var window = new MainWindow { DataContext = vm };
        try
        {
            Assert.True(vm.IsSetupOpen);
            Assert.False(vm.IsSetupVisible);
            window.Show();
            var mark = window.FindControl<StartupMark>("StartupOverlay")!;
            if (mark.IsVisible) Assert.False(vm.IsSetupVisible);
            mark.Finish();
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsSetupVisible);
            Assert.True(window.FindControl<Panel>("SidebarHost")!.IsEffectivelyEnabled);
            vm.SkipSetupCommand.Execute(null);
            mark.Finish();
            Assert.False(vm.IsSetupVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void EscapeRestoresRecommendationsAndDoesNotRepeat()
    {
        using var scope = new TempAppDataScope();
        using (var vm = Open())
        {
            Assert.True(vm.IsSetupOpen);
            Assert.True(vm.LauncherSettingsVm.MaterialYouEnabled);
            Assert.Equal(ZenithTheme.DefaultAccent, ZenithTheme.AccentHex);
            var palette = MaterialYouPalette.Generate(Color.Parse(ZenithTheme.DefaultAccent), false);
            Assert.Equal(palette.Accent, Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["AccentBrush"]).Color);
            Assert.Equal(palette.Bg, Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current.Resources["BgBrush"]).Color);
            var setup = new FirstRunSetup { DataContext = vm };
            var window = new Window { Width = 780, Height = 440, Content = setup };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.True(setup.FindControl<Button>("LauncherTab")!.Focus());
                window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.True(setup.FindControl<StackPanel>("Launcher")!.IsVisible);
                var oldPage = setup.FindControl<StackPanel>("Appearance")!;
                Assert.False(oldPage.IsVisible && oldPage.IsHitTestVisible);
                ZenithMotion.Configure(true, true, false, true, true, true, true);
                Assert.False(oldPage.IsVisible);
                ZenithMotion.Configure(true, true, true, true, true, true, true);
                vm.SetupDirectory = Path.Combine(scope.Dir, "skipped");
                vm.LauncherSettingsVm.SelectThemeCard("mint");
                vm.LauncherSettingsVm.SelectedThemeMode = "Light";
                vm.LauncherSettingsVm.MaterialYouEnabled = false;
                vm.LauncherSettingsVm.UiAnimStartupEnabled = false;
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.False(vm.IsSetupOpen);
                vm.FlushPendingConfigSave();
            }
            finally { window.Close(); }
        }
        LauncherConfigData.ResetCacheForTests();
        var saved = LauncherConfigData.Load();
        Assert.True(saved.IsSetupCompleted);
        Assert.False(Directory.Exists(Path.Combine(scope.Dir, "skipped")));
        Assert.True(saved.MaterialYouEnabled);
        Assert.True(saved.UiAnimStartupEnabled);
        Assert.Equal("Dark", saved.ThemeMode);
        Assert.Equal(ZenithTheme.DefaultAccent, saved.SimpleAccentColor);
        Assert.Equal(ZenithTheme.GenerateHarmonizedPalette(ZenithTheme.DefaultAccent, "Dark", true).BgColor, saved.BgColor);
        using var reopened = Open();
        Assert.False(reopened.IsSetupOpen);
    }

    [AvaloniaFact]
    public async Task FinishPreservesLivePaletteAndStartupChoice()
    {
        using var scope = new TempAppDataScope();
        try
        {
            using (var vm = Open())
            {
                Assert.True(vm.IsSetupOpen);
                var settings = vm.LauncherSettingsVm;
                settings.SelectThemeCard("mint");
                settings.SelectedThemeMode = "Light";
                settings.MaterialYouEnabled = false;
                settings.UiAnimStartupEnabled = false;
                var actual = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["AccentBrush"]);
                Assert.Equal(Color.Parse("#06B6D4"), actual.Color);
                Assert.True(vm.HasSetupDoctor);
                Assert.True(vm.HasSetupParticles);
                Assert.Equal(ZenithPaths.AppDataDir, vm.SetupDirectory);
                vm.SetupDirectory = Path.Combine(scope.Dir, "different");
                vm.ResetSetupFolderCommand.Execute(null);
                Assert.Equal(ZenithPaths.AppDataDir, vm.SetupDirectory);
                vm.SetupDoctor = true;
                vm.SetupParticles = false;
                await vm.FinishSetupCommand.ExecuteAsync(null);
                Assert.False(vm.IsSetupOpen);
                vm.FlushPendingConfigSave();
            }
            LauncherConfigData.ResetCacheForTests();
            using var reopened = Open();
            Assert.False(reopened.IsSetupOpen);
            var prompts = 0;
            reopened.PluginsManager.TrustConfirmationHandler = _ =>
            {
                prompts++;
                return Task.FromResult(false);
            };
            await reopened.PluginsManager.PromptUpgradedBundledPluginsAsync();
            Assert.Equal(0, prompts);
            Assert.Contains(reopened.PluginsManager.Plugins, p => p.Id == "crash-doctor" && p.IsEnabled && !p.NeedsTrust);
            Assert.Contains(reopened.PluginsManager.Plugins, p => p.Id == "background-particles" && !p.IsEnabled);
            var saved = reopened.GetLauncherConfigSnapshot();
            Assert.Equal("mint", saved.SelectedThemeCardId);
            Assert.Equal("Light", saved.ThemeMode);
            Assert.False(saved.MaterialYouEnabled);
            Assert.False(saved.UiAnimStartupEnabled);
            Assert.Equal(ZenithTheme.GenerateHarmonizedPalette("#06B6D4", "Light").BgColor, saved.BgColor);
        }
        finally
        {
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            ZenithTheme.Apply(new LauncherConfigData());
        }
    }

    [AvaloniaFact]
    public void LegacyFalseMarkerAndMissingSimpleSeedKeepExplicitColor()
    {
        using var scope = new TempAppDataScope();
        File.WriteAllText(ZenithPaths.ConfigFilePath, """
            { "IsSetupCompleted": false, "SelectedThemeCardId": "custom", "AccentColor": "#AC2955",
              "CustomAccentColor": "#AC2955", "MaterialYouEnabled": false, "ThemeMode": "Light" }
            """);
        using var vm = Open();
        Assert.False(vm.IsSetupOpen);
        var snapshot = vm.GetLauncherConfigSnapshot();
        Assert.Equal("#AC2955", snapshot.AccentColor);
        Assert.Equal("custom", snapshot.SelectedThemeCardId);
        Assert.False(snapshot.MaterialYouEnabled);
        Assert.Equal("Light", snapshot.ThemeMode);
    }
}
