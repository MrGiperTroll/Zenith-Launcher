using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Controls;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class EditInstancePersistenceTests
{
    [AvaloniaFact]
    public async Task EditInstance_SettingRamTo512_PersistsImmediatelyOnNavigateToProfiles()
    {
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            var created = await instances.CreateInstanceAsync("LowRamPack", "1.20.1", "Forge");
            Assert.NotNull(created);

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            try
            {
                mainVm.NavigateToEditInstance(created!, "Settings");
                Dispatcher.UIThread.RunJobs();

                Assert.NotNull(mainVm.CurrentEditInstanceVm);
                mainVm.CurrentEditInstanceVm!.RamMb = 512;
                Assert.True(mainVm.CurrentEditInstanceVm.CanResetMemory);

                mainVm.NavigateToProfiles();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(512, created.RamMb);

                // Verify persistence survives fresh InstanceService load from disk and reopening editor
                var reloadedService = new InstanceService();
                var reloaded = reloadedService.GetInstances().Single(i => i.Id == created.Id);
                Assert.Equal(512, reloaded.RamMb);

                using var reopenedVm = new EditInstanceViewModel(reloaded, mainVm, reloadedService);
                Assert.Equal(512, reopenedVm.RamMb);
                Assert.True(reopenedVm.CanResetMemory);
            }
            finally
            {
                mainVm.PluginsManager.Dispose();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
        }
    }

    [AvaloniaFact]
    public async Task EditInstance_InlineRam512EditWithoutEnter_CommitsAndSavesWhenDetached()
    {
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            var created = await instances.CreateInstanceAsync("InlineRamPack", "1.20.1", "Forge");
            Assert.NotNull(created);

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var window = new Window
            {
                Width = 1024,
                Height = 720,
                DataContext = mainVm
            };
            var hostContent = new ContentControl();
            window.Content = hostContent;
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                mainVm.NavigateToEditInstance(created!, "Settings");
                var editView = new EditInstanceView { DataContext = mainVm.CurrentEditInstanceVm };
                hostContent.Content = editView;
                Dispatcher.UIThread.RunJobs();

                var ramCard = editView.GetVisualDescendants().OfType<RamCardControl>().FirstOrDefault();
                Assert.NotNull(ramCard);

                var badgeContainer = ramCard!.GetVisualDescendants().OfType<Border>()
                    .First(b => b.Name == "BadgeContainer");
                var pointer = new Pointer(1, PointerType.Mouse, true);
                var pointerArgs = new PointerEventArgs(
                    InputElement.PointerReleasedEvent,
                    badgeContainer,
                    pointer,
                    window,
                    new Point(4, 4),
                    0,
                    new PointerPointProperties(),
                    KeyModifiers.None);
                badgeContainer.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, pointerArgs));
                Dispatcher.UIThread.RunJobs();

                var textBox = ramCard.GetVisualDescendants().OfType<TextBox>()
                    .First(tb => tb.Name == "EditTextBox");
                Assert.True(textBox.IsVisible);
                textBox.Text = "512";

                // Detach view via navigation without hitting Enter or manually moving focus first
                hostContent.Content = new TextBlock { Text = "Profiles" };
                mainVm.NavigateToProfiles();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(512, created.RamMb);

                var reloadedService = new InstanceService();
                var reloaded = reloadedService.GetInstances().Single(i => i.Id == created.Id);
                Assert.Equal(512, reloaded.RamMb);
            }
            finally
            {
                window.Close();
                mainVm.PluginsManager.Dispose();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
        }
    }
}
