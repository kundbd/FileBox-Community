using System.IO;

namespace UnZipTool.App.ViewModels;

/// <summary>
/// 图片转换队列中的一项。
///
/// 比文档队列项简单得多：图片转换是本机自带能力，
/// 不存在"能不能转"的问题，所以不需要转换方案（ConversionPlan）那套东西。
/// 属性都是构造时算好的只读值，因此也不需要变更通知。
/// </summary>
public sealed class ImageItem
{
    public ImageItem(string sourcePath)
    {
        SourcePath = sourcePath;
        FileName = Path.GetFileName(sourcePath);
        Extension = Path.GetExtension(sourcePath).TrimStart('.').ToUpperInvariant();

        try
        {
            SizeBytes = new FileInfo(sourcePath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SizeBytes = 0;
        }
    }

    /// <summary>源文件完整路径。</summary>
    public string SourcePath { get; }

    /// <summary>文件名。</summary>
    public string FileName { get; }

    /// <summary>源格式（大写扩展名），供列表显示。</summary>
    public string Extension { get; }

    /// <summary>源文件体积。</summary>
    public long SizeBytes { get; }

    /// <summary>列表副标题：源格式与体积。</summary>
    public string DetailText => string.IsNullOrEmpty(Extension)
        ? FormatSize(SizeBytes)
        : $"{Extension} · {FormatSize(SizeBytes)}";

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F1} KB",
        _ => $"{bytes} B",
    };
}
