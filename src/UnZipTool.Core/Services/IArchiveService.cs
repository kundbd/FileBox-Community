using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 压缩包解压服务抽象，由 UI 层通过构造函数注入。
/// </summary>
public interface IArchiveService
{
    /// <summary>
    /// 判断指定文件是否为受支持的压缩包格式（按扩展名预判）。
    /// </summary>
    /// <param name="filePath">文件完整路径。</param>
    bool IsSupportedFile(string filePath);

    /// <summary>
    /// 打开压缩包并读取全部文件条目（不含目录条目）。
    /// </summary>
    /// <param name="path">压缩包完整路径。</param>
    /// <returns>条目信息列表：文件名、大小、压缩后大小、修改时间。</returns>
    /// <exception cref="Exceptions.ArchiveFileNotFoundException">文件不存在。</exception>
    /// <exception cref="Exceptions.UnsupportedFormatException">格式无法识别。</exception>
    /// <exception cref="Exceptions.CorruptedArchiveException">文件损坏或读取失败。</exception>
    IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path, string? password = null);

    /// <summary>
    /// 异步解压压缩包到目标目录（不存在会自动创建），按文件数量上报进度百分比（0-100）。
    /// </summary>
    /// <param name="archivePath">压缩包完整路径。</param>
    /// <param name="destDir">目标目录。</param>
    /// <param name="progress">进度回调（百分比），回调在捕获的同步上下文中执行。</param>
    /// <param name="cancellationToken">取消令牌，触发后抛出 <see cref="OperationCanceledException"/>。</param>
    /// <exception cref="Exceptions.ArchiveFileNotFoundException">文件不存在。</exception>
    /// <exception cref="Exceptions.UnsupportedFormatException">格式无法识别。</exception>
    /// <exception cref="Exceptions.CorruptedArchiveException">文件损坏或读取失败。</exception>
    /// <exception cref="Exceptions.ArchiveEncryptedException">压缩包需要密码。</exception>
    /// <exception cref="OperationCanceledException">解压被取消。</exception>
    /// <param name="password">
    /// 加密压缩包的密码；<see langword="null"/> 表示未提供。
    /// 包确实加密而又没给密码时抛 <see cref="Exceptions.ArchiveEncryptedException"/>。
    /// </param>
    Task ExtractToDirectoryAsync(
        string archivePath,
        string destDir,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        string? password = null);

    /// <summary>
    /// 异步解压压缩包内的**单个条目**到指定文件路径。
    ///
    /// 用途：「双击预览」——用户想快速看一眼包里的某个文档或图片，
    /// 不必先整包解压。实现上解到临时目录，再交给系统默认程序打开。
    /// </summary>
    /// <param name="archivePath">压缩包完整路径。</param>
    /// <param name="entryKey">
    /// 条目的完整相对路径（与 <see cref="ArchiveEntryInfo.FileName"/> 一致）。
    /// 大小写敏感 —— 压缩包内的路径是区分大小写的。
    /// </param>
    /// <param name="destFilePath">目标文件的完整路径；所在目录不存在会自动创建。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <exception cref="Exceptions.ArchiveFileNotFoundException">压缩包不存在。</exception>
    /// <exception cref="Exceptions.UnsupportedFormatException">格式无法识别。</exception>
    /// <exception cref="Exceptions.CorruptedArchiveException">文件损坏或读取失败。</exception>
    /// <exception cref="Exceptions.ArchiveEncryptedException">压缩包需要密码。</exception>
    /// <exception cref="Exceptions.ArchiveEntryNotFoundException">包内没有该条目。</exception>
    /// <exception cref="OperationCanceledException">操作被取消。</exception>
    Task ExtractEntryAsync(
        string archivePath,
        string entryKey,
        string destFilePath,
        CancellationToken cancellationToken = default,
        string? password = null);

    /// <summary>
    /// 异步解压压缩包内的**指定若干条目**到目标目录。
    ///
    /// 用途：大压缩包里只要几个文件时，不必整包解开。
    /// 与 <see cref="ExtractToDirectoryAsync"/> 的区别只在于"解哪些"，
    /// 安全性（路径穿越防护、时间戳还原）走的是同一套选项。
    /// </summary>
    /// <param name="archivePath">压缩包完整路径。</param>
    /// <param name="destDir">目标目录。</param>
    /// <param name="entryKeys">
    /// 要解出的条目名（与 <see cref="Models.ArchiveEntryInfo.FileName"/> 一致，大小写敏感）。
    /// 默认忽略包内不存在的名字。启用严格选择时，缺少任一条目均会在写入前报错。
    /// </param>
    /// <param name="progress">进度回调（百分比，按**选中条目数**计算）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="password">加密压缩包的密码。</param>
    /// <exception cref="Exceptions.ArchiveFileNotFoundException">压缩包不存在。</exception>
    /// <exception cref="Exceptions.UnsupportedFormatException">格式无法识别。</exception>
    /// <exception cref="Exceptions.CorruptedArchiveException">文件损坏或读取失败。</exception>
    /// <exception cref="Exceptions.ArchiveEncryptedException">压缩包需要密码。</exception>
    /// <exception cref="OperationCanceledException">操作被取消。</exception>
    Task ExtractEntriesAsync(
        string archivePath,
        string destDir,
        IReadOnlyCollection<string> entryKeys,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        string? password = null);
}
