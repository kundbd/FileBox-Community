using System.Globalization;
using System.IO;
using System.Windows.Data;

namespace UnZipTool.App.Converters;

/// <summary>
/// 文件名 → Segoe MDL2 Assets 字形（按扩展名映射文件类型图标）。
/// 用于「包内文件」列表首列：让一屏条目可被快速扫读，而不是一片纯文本。
/// </summary>
public sealed class FileGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => GlyphFor(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static string GlyphFor(string? fileName)
    {
        // 目录条目：压缩包内常常只含目录记录（不做递归展开）
        if (string.IsNullOrEmpty(fileName))
        {
            return "\uE7C3";
        }

        if (fileName.EndsWith('/') || fileName.EndsWith('\\'))
        {
            return "\uE8B7"; // Folder
        }

        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            // 嵌套压缩包
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".tgz" or ".bz2" or ".xz" or ".cab"
                => "\uE7B8", // Package

            // 文档
            ".txt" or ".md" or ".log" or ".ini" or ".json" or ".xml" or ".yml" or ".yaml" or ".csv"
                => "\uE8A5", // Document
            ".doc" or ".docx" or ".rtf" or ".odt"
                => "\uE8A5",
            ".xls" or ".xlsx" or ".ods"
                => "\uE9F9", // ExcelDocument
            ".ppt" or ".pptx" or ".odp"
                => "\uE8A5",
            ".pdf"
                => "\uE8A5",

            // 图片
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".svg" or ".tif" or ".tiff"
                => "\uEB9F", // Photo

            // 音频
            ".mp3" or ".wav" or ".flac" or ".aac" or ".m4a" or ".ogg" or ".wma"
                => "\uE8D6", // MusicInfo

            // 视频
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm" or ".m4v" or ".rmvb"
                => "\uE714", // Video

            // 可执行 / 脚本
            ".exe" or ".msi" or ".dll" or ".bat" or ".cmd" or ".ps1" or ".sh" or ".appx" or ".msix"
                => "\uE756", // Application

            _ => "\uE7C3" // Page
        };
    }
}

/// <summary>
/// 文件名 → 图标画刷键（分类着色）。
/// 返回的是资源键字符串，由 XAML 侧经 DynamicResource 解析，
/// 这样颜色仍然集中在 DesignTokens.xaml 单点维护。
/// </summary>
public sealed class FileGlyphBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => KeyFor(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static string KeyFor(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return "TextFillColorTertiaryBrush";
        }

        if (fileName.EndsWith('/') || fileName.EndsWith('\\'))
        {
            return "WarningBrush"; // 目录：琥珀，与 Windows 资源管理器一致
        }

        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".tgz" or ".bz2" or ".xz" or ".cab"
                => "AccentSolidBrush",   // 嵌套压缩包用品牌色，呼应产品定位
            ".doc" or ".docx" or ".rtf" or ".odt" or ".xls" or ".xlsx" or ".ods"
                or ".ppt" or ".pptx" or ".odp" or ".pdf"
                => "DangerBrush",        // 文档：红（与 Office 习惯一致）
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".svg"
                => "AccentSolidBrush",
            ".mp3" or ".wav" or ".flac" or ".aac" or ".m4a" or ".ogg" or ".wma"
                or ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm"
                => "SuccessBrush",       // 音视频：绿
            ".exe" or ".msi" or ".dll" or ".bat" or ".cmd" or ".ps1" or ".sh"
                => "WarningBrush",
            _ => "TextFillColorTertiaryBrush"
        };
    }
}
