using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.ViewModels.Pages;

public class ThemeSwatchModel
{
    public string Hex { get; }
    public IBrush ColorBrush { get; }

    public ThemeSwatchModel(string hex)
    {
        Hex = hex;
        ColorBrush = Color.TryParse(hex, out var c) ? new SolidColorBrush(c) : Brushes.White;
    }
}

public class ThemeCardModel : ObservableObject
{
    public string Id { get; set; } = "";
    public bool IsCustom { get; set; }

    private string _name = "";
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    private string _accentHex = "";
    public string AccentHex
    {
        get => _accentHex;
        set => SetProperty(ref _accentHex, value);
    }

    private IBrush _accentBrush = Brushes.Transparent;
    public IBrush AccentBrush
    {
        get => _accentBrush;
        set
        {
            if (SetProperty(ref _accentBrush, value))
            {
                OnPropertyChanged(nameof(CardBorderBrush));
                OnPropertyChanged(nameof(RadioBorderBrush));
            }
        }
    }

    private IBrush _softBrush = Brushes.Transparent;
    public IBrush SoftBrush
    {
        get => _softBrush;
        set => SetProperty(ref _softBrush, value);
    }

    public void UpdateColor(string hex)
    {
        if (!Color.TryParse(hex, out var color))
            color = Colors.White;

        AccentHex = ZenithTheme.ColorToHex(color);
        AccentBrush = new SolidColorBrush(color);
        SoftBrush = new SolidColorBrush(Color.FromArgb(0x40, color.R, color.G, color.B));
    }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(CardBorderBrush));
                OnPropertyChanged(nameof(CardBorderThickness));
                OnPropertyChanged(nameof(RadioBorderBrush));
                OnPropertyChanged(nameof(NameForegroundBrush));
            }
        }
    }

    public void NotifyBrushesChanged()
    {
        OnPropertyChanged(nameof(CardBorderBrush));
        OnPropertyChanged(nameof(RadioBorderBrush));
        OnPropertyChanged(nameof(NameForegroundBrush));
    }

    public IBrush CardBorderBrush
    {
        get
        {
            if (IsSelected) return AccentBrush;
            return Avalonia.Application.Current?.Resources.TryGetValue("BorderDarkBrush", out var b) == true && b is IBrush br
                ? br
                : new SolidColorBrush(Color.Parse("#25272D"));
        }
    }

    public Thickness CardBorderThickness => IsSelected ? new Thickness(1.5) : new Thickness(1);

    public IBrush RadioBorderBrush
    {
        get
        {
            if (IsSelected) return AccentBrush;
            return Avalonia.Application.Current?.Resources.TryGetValue("BorderDarkBrush", out var b) == true && b is IBrush br
                ? br
                : new SolidColorBrush(Color.Parse("#25272D"));
        }
    }

    public IBrush NameForegroundBrush
    {
        get
        {
            if (IsSelected)
            {
                return Avalonia.Application.Current?.Resources.TryGetValue("TextPrimaryBrush", out var b) == true && b is IBrush br
                    ? br
                    : Brushes.White;
            }
            return Avalonia.Application.Current?.Resources.TryGetValue("TextSecondaryBrush", out var b2) == true && b2 is IBrush br2
                ? br2
                : new SolidColorBrush(Color.Parse("#8E929B"));
        }
    }
}
