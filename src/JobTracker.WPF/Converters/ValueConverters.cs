using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using JobTracker.Domain.Enums;

namespace JobTracker.WPF.Converters;

[ValueConversion(typeof(bool), typeof(Visibility))]
public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool boolValue = value is true;
        bool invert = parameter?.ToString()?.ToLower() == "inverse";
        if (invert) boolValue = !boolValue;
        return boolValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility.Visible;
}

[ValueConversion(typeof(object), typeof(Visibility))]
public class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
        => value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

[ValueConversion(typeof(ApplicationStatus), typeof(SolidColorBrush))]
public class StatusToColorConverter : IValueConverter
{
    private static readonly Dictionary<ApplicationStatus, SolidColorBrush> BrushCache = new()
    {
        [ApplicationStatus.Applied]       = CreateFrozenBrush(134, 183, 255),
        [ApplicationStatus.Screening]     = CreateFrozenBrush(188, 166, 255),
        [ApplicationStatus.Interview]     = CreateFrozenBrush(255, 202, 120),
        [ApplicationStatus.TechnicalTest] = CreateFrozenBrush(255, 167, 127),
        [ApplicationStatus.Offer]         = CreateFrozenBrush(98, 230, 188),
        [ApplicationStatus.Accepted]      = CreateFrozenBrush(134, 235, 138),
        [ApplicationStatus.Rejected]      = CreateFrozenBrush(255, 147, 159),
        [ApplicationStatus.Withdrawn]     = CreateFrozenBrush(173, 187, 210),
    };

    private static readonly SolidColorBrush DefaultBrush = CreateFrozenBrush(72, 79, 88);

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is ApplicationStatus status && BrushCache.TryGetValue(status, out var brush)
            ? brush
            : DefaultBrush;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

[ValueConversion(typeof(object), typeof(bool))]
public class NullToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isNull = value is null;
        bool invert = parameter?.ToString()?.ToLower() == "inverse";
        return invert ? isNull : !isNull;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

[ValueConversion(typeof(int), typeof(string))]
public class DaysToUrgencyConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is int days ? days switch
        {
            <= 3  => $"{days}d 🟢",
            <= 7  => $"{days}d 🟡",
            <= 14 => $"{days}d 🟠",
            _     => $"{days}d 🔴"
        } : "—";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>
/// Shows an element based on a count. parameter "zero" → visible only when count == 0
/// (e.g. the "Set first interview" item); parameter "positive" → visible when count &gt; 0
/// (the "new instance" / "modify" items). Keeps the right-click menu's two rules in sync.
/// </summary>
[ValueConversion(typeof(int), typeof(Visibility))]
public class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        int count = value is int i ? i : 0;
        bool wantZero = parameter?.ToString()?.ToLowerInvariant() == "zero";
        bool show = wantZero ? count == 0 : count > 0;
        return show ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

[ValueConversion(typeof(bool), typeof(string))]
public class BoolToStringConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool boolValue = value is true;
        // parameter format: "TrueString|FalseString"
        string[] parts = parameter?.ToString()?.Split('|') ?? new[] { "True", "False" };
        return boolValue ? parts[0] : (parts.Length > 1 ? parts[1] : "False");
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}
