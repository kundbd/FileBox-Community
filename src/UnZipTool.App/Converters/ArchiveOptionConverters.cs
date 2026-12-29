using System.Globalization;
using System.Windows.Data;
using UnZipTool.Core.Models;

namespace UnZipTool.App.Converters;

/// <summary>
/// 压缩格式 → 显示名。
/// 放在转换器里而不是给枚举加 Display 特性：显示文案属于界面层，
/// Core 不应关心"怎么显示给用户看"。
/// </summary>
public sealed class FormatNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is ArchiveWriteFormat format
            ? ArchiveWriteFormats.DisplayName(format)
            : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>压缩级别 → 显示名。</summary>
public sealed class LevelNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value switch
        {
            ArchiveCompressionLevel.Fast => "快速（体积较大）",
            ArchiveCompressionLevel.Maximum => "最大（耗时较长）",
            ArchiveCompressionLevel.Normal => "标准（推荐）",
            _ => string.Empty,
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>图片目标格式 → 显示名。</summary>
public sealed class ImageFormatNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is ImageTargetFormat format
            ? ImageFormats.DisplayName(format)
            : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>文档目标格式 → 显示名。</summary>
public sealed class DocumentTargetNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is DocumentTargetFormat format
            ? DocumentTargets.DisplayName(format)
            : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
