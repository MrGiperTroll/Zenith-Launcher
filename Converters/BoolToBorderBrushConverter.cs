using System;
using System.Globalization;
using Avalonia.Data.Converters;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Converters;

public class BoolToBorderBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return ThemeBrush.Get(value is true ? "AccentBrush" : "BorderCardSoftBrush");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotImplementedException();
}
