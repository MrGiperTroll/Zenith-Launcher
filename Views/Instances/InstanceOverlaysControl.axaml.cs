using Avalonia.Controls;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Views.Instances;

public partial class InstanceOverlaysControl : UserControl
{
    public InstanceOverlaysControl()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(ConflictListScroll, wheelStep: 68.0, damping: 16.0);
    }
}
