using System.Globalization;

namespace Yuewei;

/// <summary>int == parameter → true. Used for radio-button groups bound to an enum index.</summary>
public sealed class IntEqualsConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value == null || parameter == null) return false;
        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.Ordinal);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        // radio buttons push false when they get unchecked; only the checked one owns the value
        if (value is bool b && b && parameter != null && int.TryParse(parameter.ToString(), out var i))
            return i;
        return System.Windows.DependencyProperty.UnsetValue;
    }
}
