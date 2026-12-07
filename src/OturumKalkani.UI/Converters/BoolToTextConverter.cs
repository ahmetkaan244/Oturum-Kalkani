using System.Globalization;
using System.Windows.Data;

namespace OturumKalkani.UI.Converters;

/// <summary>bool → "Aktif" / "Pasif" metni.</summary>
public sealed class BoolToTextConverter : IValueConverter
{
    public string TrueText { get; set; } = "Aktif";
    public string FalseText { get; set; } = "Pasif";

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool flag && flag ? TrueText : FalseText;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
