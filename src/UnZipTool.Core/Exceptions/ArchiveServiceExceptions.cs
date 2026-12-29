using System.IO;

namespace UnZipTool.Core.Exceptions;

// 注意：基类刻意命名为 ArchiveServiceException，
// 避免与 SharpCompress.Common.ArchiveException 在同一文件 using 时产生二义性。

/// <summary>解压服务异常基类，UI 层可统一按 <see cref="ArchiveServiceException"/> 捕获展示。</summary>
public class ArchiveServiceException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>压缩包文件不存在或不可访问。</summary>
public sealed class ArchiveFileNotFoundException(string path, Exception? innerException = null)
    : ArchiveServiceException($"压缩包不存在或不可访问：{path}", innerException);

/// <summary>
/// 压缩包格式不受支持（**扩展名本身就不在我们支持的列表里**）。
///
/// ⚠️ 只用于"这个类型我们不支持"。**不要**用它表示"文件坏了" ——
/// 用户拿一个 .zip 来，你告诉他"不支持 zip 格式"，他只会去换个软件，
/// 而真正该做的是重新下载。两条指引方向完全不同。
/// 文件损坏请用 <see cref="CorruptedArchiveException"/>。
/// </summary>
public sealed class UnsupportedFormatException(string path, Exception? innerException = null)
    : ArchiveServiceException(
        $"不支持的压缩包格式：{Path.GetFileName(path)}。仅支持 zip / rar / 7z / tar / tar.gz / tar.bz2 / tar.xz",
        innerException);

/// <summary>
/// 压缩包已损坏、读取中断或数据不完整（含多卷缺失分卷）。
///
/// 也用于**扩展名声称是压缩包、但内容识别不出来**的情况 ——
/// 那实质是"文件与扩展名不符或已损坏"，不是"格式不受支持"。
/// </summary>
public sealed class CorruptedArchiveException : ArchiveServiceException
{
    /// <param name="path">出问题的文件路径。</param>
    /// <param name="innerException">底层异常。</param>
    public CorruptedArchiveException(string path, Exception? innerException = null)
        : base(BuildMessage(path), innerException)
    {
    }

    /// <summary>
    /// 分卷包要说清"可能缺卷"。
    ///
    /// 纯字节切分没有"我是最后一卷"的标记，所以**缺少末尾几卷时无法在拼接阶段发现**，
    /// 只能等解压器报错。此时若沿用"文件已损坏"，用户会去重新下载整个包；
    /// 而真正该做的是把缺的那一卷找回来 —— 两条指引方向完全不同。
    /// </summary>
    private static string BuildMessage(string path)
    {
        var name = Path.GetFileName(path);

        return Core.IO.ArchiveInput.IsVolumePart(path)
            ? $"「{name}」不是有效的压缩包，或分卷不完整。请确认全部卷都在同一个文件夹里。"
            : $"「{name}」不是有效的压缩包，或文件已损坏不完整。";
    }
}

/// <summary>
/// 压缩包被加密，需要密码才能解压。
///
/// 抛出它意味着「**这一次尝试**没有可用密码」，而不是「本程序不支持加密包」——
/// 界面路径与右键 <c>--extract</c>（非 quiet）都会据此向用户索取密码后重试。
/// </summary>
public sealed class ArchiveEncryptedException(string path, Exception? innerException = null)
    : ArchiveServiceException($"压缩包已加密，需要密码：{path}", innerException);

/// <summary>
/// 压缩包能打开，但里面没有指定名称的条目。
///
/// 用于「按条目解压」（双击预览）：用户在列表里点了一项，
/// 但读取时该条目已不存在 —— 典型场景是列表是几分钟前加载的，
/// 而这期间压缩包被别的程序改过。
/// </summary>
public sealed class ArchiveEntryNotFoundException(string path, string entryName)
    : ArchiveServiceException($"压缩包内找不到条目「{entryName}」：{Path.GetFileName(path)}");

/// <summary>Two archive members would share a Windows filename or conflict as a file and directory.</summary>
public sealed class ArchiveEntryConflictException(string name)
    : ArchiveServiceException($"压缩包内路径冲突：{name}。同名、仅大小写不同或文件与目录同路径的条目不能安全写入。请单独选择无冲突的文件。");

/// <summary>A destination exists without approval or is the wrong type.</summary>
public sealed class ArchiveDestinationConflictException(string path)
    : ArchiveServiceException($"目标路径已存在或与压缩包内的文件类型冲突，未覆盖：{path}。请换一个文件夹或检查后重试。")
{
    public string DestinationPath { get; } = path;
}

/// <summary>The caller supplied a local expansion limit lower than the hard safety limits.</summary>
public sealed class ArchiveExpansionLimitException(long maximumBytes)
    : ArchiveServiceException($"解压内容超过本次操作设定的 {maximumBytes:N0} 字节安全上限，已停止。")
{
    public long MaximumBytes { get; } = maximumBytes;
}
