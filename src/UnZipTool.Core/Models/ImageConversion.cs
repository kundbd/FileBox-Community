using System;
using System.Collections.Generic;
using System.IO;

namespace UnZipTool.Core.Models;

/// <summary>图片目标格式。</summary>
public enum ImageTargetFormat
{
    Png,
    Jpeg,
    Bmp,
    Gif,
    Tiff,
    /// <summary>把图片合成 PDF（每张一页）。</summary>
    Pdf,
}

/// <summary>
/// 一次图片转换请求。
/// </summary>
/// <param name="SourcePath">源图片。</param>
/// <param name="DestinationPath">输出路径。</param>
/// <param name="Format">目标格式。</param>
/// <param name="Quality">
/// 有损格式的质量（1-100）。只对 JPEG 生效；其他格式忽略。
/// 这是图片转换里最实际的一个参数 —— 一张 5 MB 照片转 90% 质量通常能到 800 KB。
/// </param>
/// <param name="MaxWidth">最大宽度（像素）；<see langword="null"/> 表示不缩放。</param>
/// <param name="MaxHeight">最大高度（像素）；<see langword="null"/> 表示不缩放。</param>
public sealed record ImageConvertOptions(
    string SourcePath,
    string DestinationPath,
    ImageTargetFormat Format,
    int Quality = 90,
    int? MaxWidth = null,
    int? MaxHeight = null)
{
    /// <summary>询问覆盖前记录的已有文件。空集合只允许新建。</summary>
    public IO.OutputApproval? ApprovedOutputs { get; init; }
}

/// <summary>
/// 图片目标格式的展示信息（供 ComboBox 的 DisplayMemberPath 绑定）。
/// </summary>
public static class ImageTargetFormatDisplay
{
    /// <summary>显示名。</summary>
    public static string DisplayName(this ImageTargetFormat format)
        => ImageFormats.DisplayName(format);
}
/// <summary>图片格式能力查询：显示名、扩展名、是否有损、是否支持透明。</summary>
public static class ImageFormats
{
    /// <summary>全部可选目标格式（界面按此顺序展示）。</summary>
    public static IReadOnlyList<ImageTargetFormat> All { get; } =
    [
        ImageTargetFormat.Png,
        ImageTargetFormat.Jpeg,
        ImageTargetFormat.Bmp,
        ImageTargetFormat.Gif,
        ImageTargetFormat.Tiff,
        ImageTargetFormat.Pdf,
    ];

    /// <summary>格式显示名。</summary>
    public static string DisplayName(ImageTargetFormat format) => format switch
    {
        ImageTargetFormat.Png => "PNG（.png，无损，支持透明）",
        ImageTargetFormat.Jpeg => "JPEG（.jpg，有损，可调质量）",
        ImageTargetFormat.Bmp => "BMP（.bmp，无压缩，体积很大）",
        ImageTargetFormat.Gif => "GIF（.gif，最多 256 色）",
        ImageTargetFormat.Tiff => "TIFF（.tif，无损，印刷常用）",
        ImageTargetFormat.Pdf => "PDF（.pdf，每张图一页）",
        _ => format.ToString(),
    };

    /// <summary>输出扩展名。</summary>
    public static string Extension(ImageTargetFormat format) => format switch
    {
        ImageTargetFormat.Png => ".png",
        ImageTargetFormat.Jpeg => ".jpg",
        ImageTargetFormat.Bmp => ".bmp",
        ImageTargetFormat.Gif => ".gif",
        ImageTargetFormat.Tiff => ".tif",
        ImageTargetFormat.Pdf => ".pdf",
        _ => ".png",
    };

    /// <summary>是否允许用户调节有损压缩质量。</summary>
    public static bool IsLossy(ImageTargetFormat format)
        => format == ImageTargetFormat.Jpeg;

    /// <summary>
    /// 是否保留透明通道。
    /// 转成 JPG / BMP / GIF 会丢掉透明（JPG 无 alpha，GIF 只有 1 位），
    /// 界面上要提前提醒，否则用户会拿到一张透明区域变黑或变白的图。
    /// </summary>
    public static bool SupportsTransparency(ImageTargetFormat format)
        => format is ImageTargetFormat.Png or ImageTargetFormat.Tiff;

    /// <summary>可被当输入读取的图片扩展名。</summary>
    public static IReadOnlySet<string> ReadableExtensions { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".jpe", ".jfif",
            ".bmp", ".gif", ".tif", ".tiff", ".ico", ".wdp", ".jxr",
        };
}

/// <summary>图片转换结果。</summary>
/// <param name="DestinationPath">输出文件。</param>
/// <param name="PixelWidth">输出宽度。</param>
/// <param name="PixelHeight">输出高度。</param>
/// <param name="SourceBytes">源文件体积。</param>
/// <param name="DestinationBytes">输出文件体积。</param>
public sealed record ImageConvertResult(
    string DestinationPath,
    int PixelWidth,
    int PixelHeight,
    long SourceBytes,
    long DestinationBytes)
{
    /// <summary>体积变化百分比（正数表示变小）。</summary>
    public double SavedPercent => SourceBytes <= 0
        ? 0
        : (1.0 - DestinationBytes / (double)SourceBytes) * 100.0;

    /// <summary>一句话摘要。</summary>
    public string Describe()
    {
        var saved = SavedPercent;
        var trend = saved >= 0 ? $"省 {saved:0.#}%" : $"增大 {-saved:0.#}%";
        return $"{Path.GetFileName(DestinationPath)}：{PixelWidth}×{PixelHeight}，"
               + $"{FormatSize(SourceBytes)} → {FormatSize(DestinationBytes)}（{trend}）";
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F1} KB",
        _ => $"{bytes} B",
    };
}
