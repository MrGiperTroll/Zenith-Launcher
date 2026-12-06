using Avalonia.Controls;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Views.Instances;

public partial class InstanceSettingsTab : UserControl
{
    public InstanceSettingsTab()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(SettingsScroll, wheelStep: 78.0, damping: 16.0);
    }
}
