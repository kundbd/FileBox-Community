using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 图片格式转换服务。
///
/// **本机自带能力，不需要任何外部引擎** —— 这是它相对文档转换最大的优势：
/// 用户装上软件就能用，不必先装 Office 或 LibreOffice。
/// 靠的是 Windows 自带的 WPF 编解码器（PNG / JPEG / BMP / GIF / TIFF / ICO / JPEG XR）。
///
///  ① 逐张解码首帧，检查资源预算后复制像素并释放源文件句柄。
///     写入单独的临时目录，成功后才替换用户确认的目标。
///
///  ② **转 JPEG / BMP / GIF 会丢透明通道**。
///     JPEG 没有 alpha，GIF 只有 1 位。直接转会得到透明区域变黑（或变白）的图，
///     用户会以为是 bug。所以这里先铺一层白底再编码，行为可预期。
///
/// PDF 输出不依赖打印队列（那条路会弹"另存为"对话框），
/// 而是自己按 PDF 规范拼装，见 <see cref="PdfImageWriter"/>。
/// </summary>
public sealed class ImageConverter : IImageConverter
{
    /// <inheritdoc />
    public bool CanRead(string path)
        => ImageFormats.ReadableExtensions.Contains(Path.GetExtension(path));

    /// <inheritdoc />
    public ImageConvertResult Convert(ImageConvertOptions options)
        => Convert(options, CancellationToken.None);

    public ImageConvertResult Convert(ImageConvertOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        var sourcePath = Path.GetFullPath(options.SourcePath);
        var destinationPath = Path.GetFullPath(options.DestinationPath);
        try
        {
            using var output = new ConversionOutput(destinationPath, null, options.ApprovedOutputs, cancellationToken);
            var source = LoadFully(sourcePath, output, cancellationToken, out var sourceBytes);
            cancellationToken.ThrowIfCancellationRequested();
            var (frame, _) = ApplyResize(source, options.MaxWidth, options.MaxHeight);
            if (options.Format == ImageTargetFormat.Pdf)
                PdfImageWriter.Write(output.FilePath, 1, _ => frame, cancellationToken);
            else
                Encode(frame, output.FilePath, options);

            var resultBytes = output.Publish(cancellationToken);
            return new ImageConvertResult(destinationPath, frame.PixelWidth, frame.PixelHeight, sourceBytes, resultBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or InvalidOperationException)
        {
            throw new ArchiveServiceException($"转换「{Path.GetFileName(sourcePath)}」失败：{ex.Message}", ex);
        }
    }

    /// <inheritdoc />
    public ImageConvertResult MergeToPdf(IReadOnlyList<string> sourcePaths, string destinationPath)
        => MergeToPdf(sourcePaths, destinationPath, CancellationToken.None);

    public ImageConvertResult MergeToPdf(
        IReadOnlyList<string> sourcePaths, string destinationPath, CancellationToken cancellationToken)
        => MergeToPdf(sourcePaths, destinationPath, cancellationToken, null);

    public ImageConvertResult MergeToPdf(IReadOnlyList<string> sourcePaths, string destinationPath,
        CancellationToken cancellationToken, IO.OutputApproval? approvedOutputs)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        cancellationToken.ThrowIfCancellationRequested();
        if (sourcePaths.Count == 0) throw new ArchiveServiceException("没有可合成的图片。");

        try
        {
            long sourceBytes = 0;
            int width = 0, height = 0;
            using var output = new ConversionOutput(destinationPath, null, approvedOutputs, cancellationToken);
            PdfImageWriter.Write(output.FilePath, sourcePaths.Count, index =>
            {
                var frame = LoadFully(sourcePaths[index], output, cancellationToken, out var bytes);
                sourceBytes = checked(sourceBytes + bytes);
                if (index == 0) (width, height) = (frame.PixelWidth, frame.PixelHeight);
                return frame;
            }, cancellationToken);

            var resultBytes = output.Publish(cancellationToken);
            return new ImageConvertResult(destinationPath, width, height, sourceBytes, resultBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or InvalidOperationException)
        {
            throw new ArchiveServiceException($"合成 PDF 失败：{ex.Message}", ex);
        }
    }

    private BitmapSource LoadFully(string path, ConversionOutput output, CancellationToken token, out long length)
    {
        if (!File.Exists(path)) throw new ArchiveServiceException($"找不到图片：{Path.GetFileName(path)}");
        if (!CanRead(path)) throw new ArchiveServiceException($"「{Path.GetExtension(path)}」不是本机可读的图片格式。");
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            length = stream.Length;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0)
                throw new ArchiveServiceException($"「{Path.GetFileName(path)}」里没有图像数据。");
            if (decoder.Frames.Count > 1 && output.ReplacesSource(path, token))
                throw new ArchiveServiceException("多帧或多页图片只能转换首帧，请另存到其他位置，保留原文件。");

            // 只取第一帧。考虑解码、铺底和编码的多份副本，单帧最多使用 512 MiB 或运行时预算的四分之一。
            var frame = decoder.Frames[0];
            var bytesPerPixel = Math.Max(4, (frame.Format.BitsPerPixel + 7) / 8);
            var budget = Math.Min(512L << 20, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4);
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0
                || (long)frame.PixelWidth * frame.PixelHeight > budget / bytesPerPixel)
                throw new ArchiveServiceException($"「{Path.GetFileName(path)}」的像素尺寸超出安全解码范围。");

            // 向独立位图复制首帧，释放源文件后仍能安全编码，包括就地覆盖的场景。
            var bitmap = new WriteableBitmap(frame);
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException
                                       or IOException or UnauthorizedAccessException or ArgumentException
                                       or System.Runtime.InteropServices.COMException)
        {
            throw new ArchiveServiceException(
                $"无法读取「{Path.GetFileName(path)}」：{ex.Message}。文件可能已损坏或格式不受支持。", ex);
        }
    }

    /// <summary>按最大边长等比缩放；不需要缩放时原样返回。</summary>
    private static (BitmapSource Frame, bool Scaled) ApplyResize(
        BitmapSource source, int? maxWidth, int? maxHeight)
    {
        if (maxWidth is not > 0 && maxHeight is not > 0)
        {
            return (source, false);
        }

        var scaleX = maxWidth is > 0 ? maxWidth.Value / (double)source.PixelWidth : 1.0;
        var scaleY = maxHeight is > 0 ? maxHeight.Value / (double)source.PixelHeight : 1.0;

        // 只缩小不放大：放大只会让图更糊、体积更大，没有意义
        var scale = Math.Min(1.0, Math.Min(scaleX, scaleY));

        if (scale >= 1.0)
        {
            return (source, false);
        }

        var transformed = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        transformed.Freeze();
        return (transformed, true);
    }

    // ───────────────────────────── 编码 ─────────────────────────────

    private static void Encode(BitmapSource frame, string destinationPath, ImageConvertOptions options)
    {
        var prepared = PrepareForEncoding(frame, options.Format);

        BitmapEncoder encoder = options.Format switch
        {
            ImageTargetFormat.Png => new PngBitmapEncoder(),

            ImageTargetFormat.Jpeg => new JpegBitmapEncoder
            {
                // 质量夹到合法区间：越界会抛异常，而用户可能从配置里传进奇怪的值
                QualityLevel = Math.Clamp(options.Quality, 1, 100),
            },

            ImageTargetFormat.Bmp => new BmpBitmapEncoder(),
            ImageTargetFormat.Gif => new GifBitmapEncoder(),
            ImageTargetFormat.Tiff => new TiffBitmapEncoder(),

            _ => throw new ArchiveServiceException($"不支持的目标格式：{options.Format}"),
        };

        encoder.Frames.Add(BitmapFrame.Create(prepared));

        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        encoder.Save(output);
    }

    /// <summary>
    /// 目标格式不带透明通道时，先合成到白底上。
    ///
    /// 不这么做的话，半透明像素转 JPEG 会变黑（alpha 被当作 0），
    /// 用户看到一张"透明区域全黑"的图会以为是 bug。
    /// 铺白底是图片处理软件的通行做法，行为可预期。
    /// </summary>
    internal static BitmapSource PrepareForEncoding(BitmapSource frame, ImageTargetFormat format)
    {
        if (ImageFormats.SupportsTransparency(format) || format == ImageTargetFormat.Pdf)
        {
            return frame;
        }

        if (!ImagePixelFormats.HasAlpha(frame.Format) && frame.Palette?.Colors.Any(c => c.A != 255) != true)
        {
            return frame;
        }

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null,
                new System.Windows.Rect(0, 0, frame.PixelWidth, frame.PixelHeight));
            context.DrawImage(frame, new System.Windows.Rect(0, 0, frame.PixelWidth, frame.PixelHeight));
        }

        var flattened = new RenderTargetBitmap(
            frame.PixelWidth, frame.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        flattened.Render(visual);
        flattened.Freeze();

        return flattened;
    }
}

/// <summary>
/// 判断像素格式是否带 alpha 通道。
///
/// 用名称白名单而不是"通道数 == 4"：<see cref="PixelFormat.Masks"/> 对部分格式
/// 会抛 <c>NotSupportedException</c>（实测 <c>PixelFormats.Default</c> 就会），
/// 拿它做判断会在运行期炸掉。这里穷举 WPF 里带 alpha 的标准格式，
/// 新格式不认识时保守返回 false —— 顶多是没铺白底，不会崩。
/// </summary>
internal static class ImagePixelFormats
{
    private static readonly HashSet<string> AlphaFormats = new(StringComparer.Ordinal)
    {
        "Bgra32", "Pbgra32",
        "Rgba64", "Prgba64",
        "Rgba128Float", "Prgba128Float",
    };

    public static bool HasAlpha(PixelFormat format)
    {
        var name = format.ToString();

        // 明确无 alpha 的先排除
        if (name is "Bgr101010" or "Indexed8" or "Bgr24" or "Bgr32"
            or "Rgb24" or "Gray8" or "Gray16" or "BlackWhite" or "Indexed1"
            or "Indexed2" or "Indexed4" or "Cmyk32")
        {
            return false;
        }

        return AlphaFormats.Contains(name)
               // 兜底：名字里带 Alpha 语义的格式
               || name.Contains("Rgba", StringComparison.Ordinal)
               || name.Contains("Bgra", StringComparison.Ordinal)
               || name.Contains("Argb", StringComparison.Ordinal);
    }
}
