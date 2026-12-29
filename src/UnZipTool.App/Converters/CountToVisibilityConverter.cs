using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace UnZipTool.App.Converters;

/// <summary>
/// 集合计数 → Visibility。
/// 默认：计数为 0 时 Visible（用于"空状态"提示浮层）；
/// 参数 "Invert"：计数大于 0 时 Visible（用于有内容时才显示的徽标等）。
/// </summary>
public sealed class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var count = value is int i ? i : 0;
        var invert = parameter as string == "Invert";
        var visible = invert ? count > 0 : count == 0;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
