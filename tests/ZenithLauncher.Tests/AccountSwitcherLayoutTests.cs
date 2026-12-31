using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Components;

namespace ZenithLauncher.Tests;

public class AccountSwitcherLayoutTests
{
    [AvaloniaFact]
    public void AccountSwitcherKeepsFooterAndEmptyStateStableWhenAccountsChange()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var accounts = new FakeAccountService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
        var sidebar = new SidebarNavigationControl { DataContext = vm };
        var window = new Window { Width = 760, Height = 520, Content = sidebar };
        var previousMotion = ZenithMotion.IsSystemMotionAllowed;
        var button = sidebar.FindControl<Button>("ProfileAccountBtn")!;
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        try
        {
            ZenithMotion.SetSystemMotionAllowed(false);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            flyout.ShowAt(button);
            vm.OpenSwitchAccountsMenu();
            Dispatcher.UIThread.RunJobs();

            var frame = Assert.IsType<Grid>(flyout.Content);
            var primary = frame.Children.OfType<Border>().Single(b => Grid.GetColumn(b) == 0);
            var submenu = frame.Children.OfType<Border>().Single(b => Grid.GetColumn(b) == 1);
            var layout = Assert.IsType<Grid>(submenu.Child);
            var list = layout.Children.OfType<ScrollViewer>().Single();
            var rows = Assert.IsType<ItemsControl>(list.Content);
            var message = layout.Children.OfType<TextBlock>().Single();
            var manage = layout.Children.OfType<Button>().Single();

            void VerifyLayout(int count, bool isEmpty)
            {
                Dispatcher.UIThread.RunJobs();
                Assert.True(submenu.IsEffectivelyVisible);
                Assert.InRange(submenu.Bounds.Height, 171, primary.Bounds.Height - 8);
                Assert.InRange(Math.Abs(primary.Bounds.Bottom - submenu.Bounds.Bottom), 0, 1);
                Assert.InRange(Math.Abs(layout.Bounds.Height - manage.Bounds.Bottom), 0, 1);
                Assert.Equal(count, rows.ItemCount);
                Assert.Equal(isEmpty, message.IsEffectivelyVisible);
                Assert.Equal(L10n.T("acc_switch_empty"), message.Text);
                Assert.True(manage.IsEffectivelyVisible);
                Assert.True(manage.IsEnabled);
                Assert.True(manage.Focus(NavigationMethod.Tab));
                var copy = primary.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.Text == L10n.T("acc_copy_username"));
                var delete = primary.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.Text == L10n.T("acc_delete_profile"));
                Assert.True(copy.IsEffectivelyVisible);
                Assert.True(delete.IsEffectivelyVisible);
                var copyButton = copy.GetVisualAncestors().OfType<Button>().Single();
                var deleteButton = delete.GetVisualAncestors().OfType<Button>().Single();
                Assert.Equal(!isEmpty, copyButton.IsEnabled);
                Assert.Equal(!isEmpty, deleteButton.IsEnabled);
            }

            VerifyLayout(1, false);
            var oneHeight = submenu.Bounds.Height;
            accounts.RemoveAccount(accounts.GetAccounts()[0].Id);
            vm.AccountsVm.RefreshAccounts();
            VerifyLayout(0, true);
            Assert.Equal(oneHeight, submenu.Bounds.Height);

            accounts.AddOfflineAccount("Alpha");
            accounts.AddOfflineAccount("Beta");
            vm.AccountsVm.RefreshAccounts();
            VerifyLayout(2, false);
            Assert.Equal(oneHeight, submenu.Bounds.Height);

            ZenithTheme.Apply(new LauncherConfigData { ThemeMode = "Light" });
            VerifyLayout(2, false);
        }
        finally
        {
            flyout.Hide();
            window.Close();
            ZenithTheme.Apply(new LauncherConfigData());
            ZenithMotion.SetSystemMotionAllowed(previousMotion);
        }
    }
}
