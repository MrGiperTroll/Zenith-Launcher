using Avalonia.Controls;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Views.Instances;

public partial class InstanceServersTab : UserControl
{
    public InstanceServersTab()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(ServersList, wheelStep: 82.0, damping: 14.0);
    }
}
