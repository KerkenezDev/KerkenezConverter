using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Dependencies;

namespace Kerkenez.Converter.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (parameter is string p && string.Equals(p, "Invert", StringComparison.OrdinalIgnoreCase))
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value is Visibility v && v == Visibility.Visible;
        if (parameter is string p && string.Equals(p, "Invert", StringComparison.OrdinalIgnoreCase))
        {
            visible = !visible;
        }

        return visible;
    }
}

public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush FallbackBrush = CreateFrozen(Colors.Transparent);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string hex || string.IsNullOrWhiteSpace(hex))
        {
            return FallbackBrush;
        }

        var trimmed = hex.Trim();
        if (!trimmed.StartsWith('#'))
        {
            return FallbackBrush;
        }

        try
        {
            var color = (Color)ColorConverter.ConvertFromString(trimmed);
            return CreateFrozen(color);
        }
        catch
        {
            return FallbackBrush;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

public sealed class AvailabilityToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush AvailableBrush = Freeze(Color.FromRgb(0x16, 0xA3, 0x4A));
    private static readonly SolidColorBrush WarningBrush = Freeze(Color.FromRgb(0xD9, 0x77, 0x06));
    private static readonly SolidColorBrush MissingBrush = Freeze(Color.FromRgb(0x6B, 0x72, 0x80));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DependencyAvailability availability
            ? availability switch
            {
                DependencyAvailability.Available => AvailableBrush,
                DependencyAvailability.Partial or DependencyAvailability.Outdated => WarningBrush,
                _ => MissingBrush
            }
            : MissingBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}

public sealed class BatchStatusToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush PendingBrush = Freeze(Color.FromRgb(0x6B, 0x72, 0x80));
    private static readonly SolidColorBrush RunningBrush = Freeze(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly SolidColorBrush SucceededBrush = Freeze(Color.FromRgb(0x16, 0xA3, 0x4A));
    private static readonly SolidColorBrush FailedBrush = Freeze(Color.FromRgb(0xDC, 0x26, 0x26));
    private static readonly SolidColorBrush CancelledBrush = Freeze(Color.FromRgb(0xD9, 0x77, 0x06));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is BatchItemStatus status
            ? status switch
            {
                BatchItemStatus.Running => RunningBrush,
                BatchItemStatus.Succeeded => SucceededBrush,
                BatchItemStatus.Failed => FailedBrush,
                BatchItemStatus.Cancelled => CancelledBrush,
                _ => PendingBrush
            }
            : PendingBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
