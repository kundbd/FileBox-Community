namespace UnZipTool.Core.Models;

/// <summary>
/// 压缩包内一个文件条目的描述信息（只读快照，与 SharpCompress 实体解耦）。
/// </summary>
/// <param name="FileName">条目在压缩包内的相对路径（文件名）。</param>
/// <param name="Size">解压后大小（字节）。</param>
/// <param name="CompressedSize">压缩后大小（字节），格式无法提供时为 0。</param>
/// <param name="ModifiedTime">条目记录的修改时间，未知时为 <see langword="null"/>。</param>
/// <param name="IsEncrypted">
/// 该条目是否加密。
///
/// zip 的中央目录是不加密的，所以**能在不提供密码的情况下列出条目**，
/// 只是解压时才会失败。有了这个标志，界面可以在用户点解压之前就提示
/// "这个包需要密码"，而不是让他等到失败才发现。
///
/// 默认 <see langword="false"/> 是为了不改动既有调用点（多数格式本就不加密）。
/// </param>
public sealed record ArchiveEntryInfo(
    string FileName,
    long Size,
    long CompressedSize,
    DateTimeOffset? ModifiedTime,
    bool IsEncrypted = false)
{
    /// <summary>大小的人类可读形式（B / KB / MB / GB），便于 UI 直接展示。</summary>
    public string SizeText => Size switch
    {
        >= 1L << 30 => $"{Size / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{Size / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{Size / (double)(1L << 10):F1} KB",
        _ => $"{Size} B"
    };
}
