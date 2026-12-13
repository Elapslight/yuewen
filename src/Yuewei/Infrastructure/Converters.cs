using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Yuewei;

/// <summary>"#RRGGBB" → SolidColorBrush (cached per colour).</summary>
public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var hex = value as string;
        if (string.IsNullOrWhiteSpace(hex)) return Brushes.Gray;
        lock (Cache)
        {
            if (Cache.TryGetValue(hex, out var b)) return b;
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                b = new SolidColorBrush(color);
                b.Freeze();
                Cache[hex] = b;
                return b;
            }
            catch
            {
                return Brushes.Gray;
            }
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Markdown → FlowDocument for the digest preview. ConverterParameter="dark" renders night colours.</summary>
public sealed class MarkdownToDocumentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var md = value as string ?? "";
        var dark = parameter is string p && p.Equals("dark", StringComparison.OrdinalIgnoreCase);
        return Services.MarkdownText.ToDocument(md, dark);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>null → Collapsed, otherwise Visible.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value == null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// "AI 结果与正文并排" (true) → SplitPane.Orientation.Horizontal；
/// 上下排列 (false) → Orientation.Vertical。
/// </summary>
public sealed class SideBySideToOrientationConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true
            ? System.Windows.Controls.Orientation.Horizontal
            : System.Windows.Controls.Orientation.Vertical;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is System.Windows.Controls.Orientation.Horizontal;
}
