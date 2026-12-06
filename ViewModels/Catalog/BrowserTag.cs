using CommunityToolkit.Mvvm.ComponentModel;

namespace ZenithLauncher.ViewModels;

public partial class BrowserTag : ObservableObject
{
    public string Name { get; init; } = "";
    public bool IsReset { get; init; }

    [ObservableProperty]
    private bool _isSelected;
}
