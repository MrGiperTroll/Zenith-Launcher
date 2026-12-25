using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace ZenithLauncher.Converters;

public static class EditInstanceWindowConverters
{
    private sealed class BoolToBrushConverter : IValueConverter
    {
        private readonly string _activeKey;
        private readonly string _inactiveKey;

        public BoolToBrushConverter(string activeKey, string inactiveKey)
        {
            _activeKey = activeKey;
            _inactiveKey = inactiveKey;
        }

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var key = value is bool b && b ? _activeKey : _inactiveKey;
            if (Application.Current is { } app &&
                app.Resources.TryGetResource(key, app.ActualThemeVariant, out var res) &&
                res is IBrush brush)
                return brush;
            return AvaloniaProperty.UnsetValue;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    private sealed class StringNotEmptyConverter : IValueConverter
    {
        public static readonly IValueConverter Instance = new StringNotEmptyConverter();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is string s && !string.IsNullOrWhiteSpace(s);

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    private sealed class BoolToZeroConverter : IValueConverter
    {
        public static readonly IValueConverter Instance = new BoolToZeroConverter();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is int i && i == 0;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    private sealed class BoolToNonZeroConverter : IValueConverter
    {
        public static readonly IValueConverter Instance = new BoolToNonZeroConverter();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is int i && i != 0;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    private sealed class StringEmptyConverter : IValueConverter
    {
        public static readonly IValueConverter Instance = new StringEmptyConverter();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is not string s || string.IsNullOrWhiteSpace(s);

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    private sealed class LongIsNotZeroConverter : IValueConverter
    {
        public static readonly IValueConverter Instance = new LongIsNotZeroConverter();
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is long l && l != 0;
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    private sealed class DateTimeIsNotDefaultConverter : IValueConverter
    {
        public static readonly IValueConverter Instance = new DateTimeIsNotDefaultConverter();
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is DateTime dt && dt != default && dt > DateTime.MinValue;
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    private sealed class CollectionIsEmptyConverter : IValueConverter
    {
        public static readonly IValueConverter Instance = new CollectionIsEmptyConverter();
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is System.Collections.IEnumerable enumerable)
                return !enumerable.GetEnumerator().MoveNext();
            return true;
        }
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    private sealed class IsNotNullConverter : IValueConverter
    {
        public static readonly IValueConverter Instance = new IsNotNullConverter();
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value != null;
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    private sealed class BoolToThicknessConverter : IValueConverter
    {
        public static readonly BoolToThicknessConverter Instance = new();
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is bool b && b ? new Avalonia.Thickness(1.5) : new Avalonia.Thickness(1);
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    private sealed class AreStringsEqualConverter : IMultiValueConverter
    {
        public static readonly AreStringsEqualConverter Instance = new();
        public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
            => values.Count >= 2 && string.Equals(values[0]?.ToString(), values[1]?.ToString(), StringComparison.Ordinal);
    }

    public static IValueConverter ActiveIcon { get; } = new BoolToBrushConverter("AccentBrush", "TextSecondaryBrush");
    public static IValueConverter ActiveText { get; } = new BoolToBrushConverter("TextPrimaryBrush", "TextSecondaryBrush");
    public static IValueConverter ActiveBorderBrush { get; } = new BoolToBrushConverter("AccentBrush", "BorderDarkBrush");
    public static IValueConverter ActiveBorderThickness { get; } = BoolToThicknessConverter.Instance;
    public static IValueConverter IsZero { get; } = BoolToZeroConverter.Instance;
    public static IValueConverter IsNonZero { get; } = BoolToNonZeroConverter.Instance;
    public static IValueConverter IsNotEmpty { get; } = StringNotEmptyConverter.Instance;
    public static IValueConverter IsEmpty { get; } = StringEmptyConverter.Instance;
    public static IValueConverter IsNotZero { get; } = LongIsNotZeroConverter.Instance;
    public static IValueConverter IsNotDefault { get; } = DateTimeIsNotDefaultConverter.Instance;
    public static IValueConverter IsCollectionEmpty { get; } = CollectionIsEmptyConverter.Instance;
    public static IValueConverter IsNotNull { get; } = IsNotNullConverter.Instance;
    public static IMultiValueConverter AreStringsEqual { get; } = AreStringsEqualConverter.Instance;
}