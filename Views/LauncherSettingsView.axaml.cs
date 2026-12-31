using Avalonia;
using Avalonia.Controls;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.Views;

public partial class LauncherSettingsView : UserControl
{
    private static ScrollViewer ScrollFor(Control page) => (ScrollViewer)((Border)page).Child!;

    public LauncherSettingsView()
    {
        InitializeComponent();
        var pages = new SwipeTrack(SettingsPages);
        pages.Entering += page => ScrollFor(page).Offset = Vector.Zero;
        foreach (var page in SettingsPages.Children)
            SmoothScrollBehavior.Attach(ScrollFor(page), wheelStep: 78.0, damping: 16.0);
        DataContextChanged += (_, _) => (DataContext as LauncherSettingsViewModel)?.EnsureAuthorAvatarLoaded();
    }
}
