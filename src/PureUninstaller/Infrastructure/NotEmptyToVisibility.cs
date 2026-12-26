using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PureUninstaller.Infrastructure;

/// <summary>空字符串、null、0、空集合时隐藏。ConverterParameter=Invert 时相反。</summary>
public sealed class NotEmptyToVisibility : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var filled = value switch
        {
            null => false,
            string s => s.Length > 0,
            bool b => b,
            int i => i != 0,
            ICollection c => c.Count > 0,
            _ => true,
        };
        if (parameter is "Invert") filled = !filled;
        return filled ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
