namespace UnZipTool.App.Models;

/// <summary>
/// 压缩包内一个文件条目的 UI 展示模型。
/// 与 Core 层的 ArchiveEntryInfo 解耦，字段命名面向界面绑定。
/// </summary>
/// <param name="Name">条目在压缩包内的相对路径（文件名）。</param>
/// <param name="Size">解压后大小（字节）。</param>
/// <param name="CompressedSize">压缩后大小（字节），格式无法提供时为 0。</param>
/// <param name="LastModifiedTime">条目记录的最后修改时间，未知时为 <see langword="null"/>。</param>
public sealed record ArchiveEntry(
    string Name,
    long Size,
    long CompressedSize,
    DateTimeOffset? LastModifiedTime)
{
    /// <summary>大小的用户可读形式（B / KB / MB / GB），供 DataGrid 列直接展示。</summary>
    public string SizeText => Size switch
    {
        >= 1L << 30 => $"{Size / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{Size / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{Size / (double)(1L << 10):F1} KB",
        _ => $"{Size} B"
    };

    /// <summary>压缩后大小的人类可读形式。</summary>
    public string CompressedSizeText => CompressedSize switch
    {
        >= 1L << 30 => $"{CompressedSize / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{CompressedSize / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{CompressedSize / (double)(1L << 10):F1} KB",
        _ => $"{CompressedSize} B"
    };
}
