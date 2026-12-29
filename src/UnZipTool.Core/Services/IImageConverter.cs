using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 图片转换服务抽象。
///
/// 与文档转换的关键区别：**图片转换不需要任何外部引擎**，
/// 靠 Windows 自带的 WPF 编解码器就能完成。所以它不是"引擎择优"，
/// 而是"本机始终可用" —— 这也意味着它在界面上不应该出现在
/// "未检测到引擎"的警告之下。
/// </summary>
public interface IImageConverter
{
    /// <summary>本机能否读取这个文件（按扩展名判断）。</summary>
    bool CanRead(string path);

    /// <summary>转换单张图片（含转 PDF）。</summary>
    /// <exception cref="Exceptions.ArchiveServiceException">
    /// 源文件不存在 / 格式不可读 / 编码失败。
    /// </exception>
    ImageConvertResult Convert(ImageConvertOptions options);

    /// <summary>把多张图片合成一个 PDF，每张一页。</summary>
    ImageConvertResult MergeToPdf(IReadOnlyList<string> sourcePaths, string destinationPath);

    /// <summary>支持取消的转换，旧实现也会在开始前检查令牌。</summary>
    ImageConvertResult Convert(ImageConvertOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options.ApprovedOutputs?.Verify(IO.ArchiveOutputTarget.Capture(
            System.IO.Path.GetFullPath(options.DestinationPath), token: cancellationToken));
        return Convert(options);
    }

    /// <summary>支持取消的多图合成。</summary>
    ImageConvertResult MergeToPdf(
        IReadOnlyList<string> sourcePaths, string destinationPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return MergeToPdf(sourcePaths, destinationPath);
    }

    /// <summary>校验合并前确认过的输出文件，兼容旧版服务实现。</summary>
    ImageConvertResult MergeToPdf(IReadOnlyList<string> sourcePaths, string destinationPath,
        CancellationToken cancellationToken, IO.OutputApproval? approvedOutputs)
    {
        cancellationToken.ThrowIfCancellationRequested();
        approvedOutputs?.Verify(IO.ArchiveOutputTarget.Capture(
            System.IO.Path.GetFullPath(destinationPath), token: cancellationToken));
        return MergeToPdf(sourcePaths, destinationPath, cancellationToken);
    }
}
