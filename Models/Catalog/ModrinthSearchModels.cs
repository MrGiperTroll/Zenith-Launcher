using CommunityToolkit.Mvvm.ComponentModel;

namespace ZenithLauncher.Models;

public class PaginationPageItem
{
    public int PageNumber { get; init; }
    public string DisplayText { get; init; } = "";
    public bool IsActive { get; init; }
    public bool IsEllipsis { get; init; }
    public bool IsClickable => !IsActive && !IsEllipsis;
}

public partial class FilterCheckItem : ObservableObject
{
    public string Name { get; init; } = "";

    [ObservableProperty]
    private bool _isSelected;
}
