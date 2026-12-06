using Avalonia.Controls;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Views.Instances;

public partial class InstanceWorldsTab : UserControl
{
    public InstanceWorldsTab()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(WorldsList, wheelStep: 82.0, damping: 14.0);
    }
}
