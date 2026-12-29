using System.Globalization;
using System.IO;
using System.Windows.Data;

namespace UnZipTool.App.Converters;

public sealed class ArchiveDisplayNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path)) return Localization.Get("添加文件，开始处理");
        var name=Path.GetFileName(path);
        return string.IsNullOrWhiteSpace(name) ? Localization.Get("添加文件，开始处理") : name;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
