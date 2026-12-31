using System.Linq;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Settings;

namespace ZenithLauncher.Tests;

public class StartupMotionTests
{
    [AvaloniaFact]
    public void StartupSwitchPersistsIndependentlyOfMaster()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);
        var settings = vm.LauncherSettingsVm;
        var view = new SettingsAppearanceTab { DataContext = settings };
        var window = new Window { Width = 900, Height = 800, Content = view };
        try
        {
            settings.IsAnimationDetailsExpanded = true;
            window.Show();
            var toggle = view.GetVisualDescendants().OfType<ToggleSwitch>().Single(c => c.Name == "StartupAnimationSwitch");
            Assert.True(toggle.IsChecked);
            Assert.True(toggle.Focus());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(settings.UiAnimStartupEnabled);
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Startup));
            Assert.True(ZenithMotion.IsCategoryEnabled(MotionCategory.PageAndCatalog));
            vm.FlushPendingConfigSave(syncToDisk: true);
            LauncherConfigData.ResetCacheForTests();
            var saved = LauncherConfigData.Load();
            Assert.False(saved.UiAnimStartupEnabled);
            settings.UiAnimStartupEnabled = true;
            settings.LoadFromConfig(saved);
            Assert.False(toggle.IsChecked);
            settings.UiAnimationsEnabled = false;
            Assert.False(toggle.IsEnabled);
            settings.UiAnimStartupEnabled = true;
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Startup));
        }
        finally
        {
            settings.UiAnimationsEnabled = true;
            settings.UiAnimStartupEnabled = true;
            window.Close();
        }
    }
}
