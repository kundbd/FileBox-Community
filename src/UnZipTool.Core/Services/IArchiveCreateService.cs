using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 压缩打包服务抽象，与 <see cref="IArchiveService"/>（解压）对称。
/// </summary>
public interface IArchiveCreateService
{
    /// <summary>
    /// 异步创建压缩包。
    ///
    /// 进度按**已读入的原始字节数**上报（0-100），而不是按文件数——
    /// 压一个大文件时按文件数上报会长时间停在 0%，看起来像卡死。
    /// </summary>
    /// <param name="options">打包参数。</param>
    /// <param name="progress">进度回调（百分比）。界面线程可使用 Progress&lt;double&gt; 接收。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>打包结果（条目数、原始体积、压缩后体积、压缩率）。</returns>
    /// <exception cref="ArgumentException">参数非法（无源文件 / 输出路径为空等）。</exception>
    /// <exception cref="Exceptions.ArchiveServiceException">源文件不可读、输出不可写等。</exception>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    Task<ArchiveCreateResult> CreateAsync(
        ArchiveCreateOptions options,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 预估一次打包的工作量（总字节数与文件数），用于界面在开始前给出提示
    /// （例如“将压缩 1,240 个文件 / 3.2 GB”）。
    /// </summary>
    /// <param name="sourcePaths">源文件 / 目录列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    (int FileCount, long TotalBytes) EstimateWorkload(
        IReadOnlyList<string> sourcePaths,
        CancellationToken cancellationToken = default);
}
