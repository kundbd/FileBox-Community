using System.IO;
using SharpCompress.Common;
using SharpCompress.Providers;
using SharpCompress.Providers.Default;

namespace UnZipTool.Core.IO;

/// <summary>
/// 归档写入器专用的压缩提供程序注册表与自定义编解码器。
/// 仅为 TarBz2 提供独立注册表实例，不修改全局默认注册表。
/// </summary>
public static class ArchiveCompressionProviders
{
    /// <summary>
    /// 为 TarBz2 写入提供的独立注册表，使用 SharpZipLib BZip2 替换默认 BZip2。
    /// </summary>
    public static CompressionProviderRegistry TarBz2Providers { get; } =
        CompressionProviderRegistry.Default.With(new SharpZipLibBZip2CompressionProvider());
}

/// <summary>
/// 基于 SharpZipLib 实现的 BZip2 压缩提供程序。
/// 压缩时固定使用 block 9 并保持底层流开放，解压时委托给 SharpCompress 默认 BZip2 实现（避免递归访问被覆盖的注册表）。
/// </summary>
public sealed class SharpZipLibBZip2CompressionProvider : CompressionProviderBase
{
    private readonly BZip2CompressionProvider _fallbackDecompressor = new();

    public override CompressionType CompressionType => CompressionType.BZip2;

    public override bool SupportsCompression => true;

    public override bool SupportsDecompression => true;

    public override Stream CreateCompressStream(Stream destination, int compressionLevel)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return new ICSharpCode.SharpZipLib.BZip2.BZip2OutputStream(destination, 9)
        {
            IsStreamOwner = false,
        };
    }

    public override Stream CreateDecompressStream(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _fallbackDecompressor.CreateDecompressStream(source);
    }

    public override Stream CreateDecompressStream(Stream source, CompressionContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _fallbackDecompressor.CreateDecompressStream(source, context);
    }

    public override ValueTask<Stream> CreateDecompressStreamAsync(Stream source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _fallbackDecompressor.CreateDecompressStreamAsync(source, cancellationToken);
    }

    public override ValueTask<Stream> CreateDecompressStreamAsync(Stream source, CompressionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _fallbackDecompressor.CreateDecompressStreamAsync(source, context, cancellationToken);
    }
}
