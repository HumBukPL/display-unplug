using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace DisplayUnplug.Views;

/// <summary>Visible when the value is true, not empty or equal to the parameter. "!" as parameter inverts it.</summary>
public sealed class VisibleWhen : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var invert = parameter as string == "!";
        var visible = value switch
        {
            bool b => b,
            string s => s.Length > 0,
            null => false,
            Enum e when parameter is string name && !invert => e.ToString() == name,
            _ => true,
        };
        return visible != invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class Not : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is false;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is false;
}
