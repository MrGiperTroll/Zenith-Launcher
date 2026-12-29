using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Pages;
using ZenithLauncher.Views;
using ZenithLauncher.Views.Settings;

namespace ZenithLauncher.Tests;

public class DisclosureKeyboardTests
{
    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void AnimationHeaderRespondsToEnterAndSpaceWithoutChangingMasterSwitch()
    {
        using var scope = new TempAppDataScope();
        var vm = new LauncherSettingsViewModel(new ThemeSettingsViewModel());
        var window = new Window { Width = 900, Height = 800, Content = new SettingsAppearanceTab { DataContext = vm } };
        try
        {
            window.Show();
            var header = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("settingsDisclosureHeader"));
            var before = vm.IsAnimationDetailsExpanded;
            var enabled = vm.UiAnimationsEnabled;
            Assert.True(header.Focus());
            Press(window, PhysicalKey.Enter);
            Assert.Equal(!before, vm.IsAnimationDetailsExpanded);
            Press(window, PhysicalKey.Space);
            Assert.Equal(before, vm.IsAnimationDetailsExpanded);
            Assert.Equal(enabled, vm.UiAnimationsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void GalleryCardOpensWithKeyboardAndEscapeRestoresFocus()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var vm = new ModpacksBrowserViewModel(instances, new ModLoaderService())
        {
            FullProject = new ModrinthFullProject { Gallery = [new ModrinthGalleryItem { Title = "Village" }] },
            SelectedDetailTab = "gallery"
        };
        var previous = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        var window = new Window { Width = 900, Height = 800, Content = new ProjectDetailsView { DataContext = vm } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var card = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("galleryCard"));
            Assert.True(card.Focus());
            Press(window, PhysicalKey.Space);
            Assert.True(vm.IsGalleryModalOpen);
            Assert.True(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "GalleryClose").IsFocused);
            Press(window, PhysicalKey.Escape);
            Assert.False(vm.IsGalleryModalOpen);
            Assert.True(card.IsFocused);
        }
        finally { window.Close(); ZenithMotion.SetEnabled(previous); }
    }
}
