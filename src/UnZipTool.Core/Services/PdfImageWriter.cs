using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 把图片写成一个最小可用的 PDF（每张图一页）。
///
/// **为什么不走 <c>Microsoft Print to PDF</c> 打印队列**：那条路会弹出"另存为"对话框，
/// 而且依赖系统里存在该打印机 —— 离线批量工具不能这样。实测过，会卡住或静默失败。
/// 所以这里按 PDF 规范直接拼装文件结构。
///
/// 图片以 **DCTDecode（JPEG）** 内嵌：PDF 规范原生支持这种流，
/// 阅读器直接交给内置 JPEG 解码器，不需要我们实现压缩算法。
/// 代价是有损（对截图里的文字不如 PNG 清晰），但换来的是极小的体积和极简的实现。
///
/// 生成的结构（PDF 1.4）：
/// <code>
/// %PDF-1.4
/// 1 0 obj  Catalog   → 指向 2 0（Pages）和 4 0（可选大纲，这里省略）
/// 2 0 obj  Pages     → Kids 列出每页
/// 每页:  Page 对象 + Contents 流 + 一个 Image XObject
/// xref 表 + trailer + %%EOF
/// </code>
/// </summary>
internal static class PdfImageWriter
{
    /// <summary>统一按 96 DPI 换算：Windows 上图片像素与显示尺寸的默认关系。</summary>
    private const double SourceDpi = 96.0;

    /// <summary>PDF 用户空间单位是 1/72 英寸。</summary>
    private const double PdfDpi = 72.0;

    /// <summary>JPEG 嵌入质量。截图以文字为主，用高质量减少锯齿。</summary>
    private const int JpegQuality = 92;

    /// <summary>逐页取首帧，按顺序写入。内存里仅保留当前页与交叉引用表。</summary>
    public static void Write(
        string destinationPath, int count, Func<int, BitmapSource> getFrame, CancellationToken cancellationToken)
    {
        if (count <= 0) throw new ArgumentException("至少需要一张图片。", nameof(count));

        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var offsets = new List<long> { 0 };   // 对象 0 是空位，PDF 的对象号从 1 开始

        WriteAscii(output, "%PDF-1.4\n");
        // 二进制标记：告诉传输工具这是二进制文件，别做换行转换
        output.Write([0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A]);

        // 对象编号分配：1 = Catalog，2 = Pages，之后每页 3 个对象（Page / Contents / Image）
        WriteObject(output, offsets, 1, "<< /Type /Catalog /Pages 2 0 R >>");
        offsets.Add(output.Position);
        WriteAscii(output, "2 0 obj\n<< /Type /Pages /Kids [");
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteAscii(output, $"{checked(3 + i * 3)} 0 R ");
        }
        WriteAscii(output, $"] /Count {count} >>\nendobj\n");

        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var image = EncodeJpeg(getFrame(i));
            cancellationToken.ThrowIfCancellationRequested();
            var pageId = 3 + i * 3;
            var contentId = pageId + 1;
            var imageId = pageId + 2;

            var widthPt = image.Width * PdfDpi / SourceDpi;
            var heightPt = image.Height * PdfDpi / SourceDpi;

            var mediaBox = FormattableString.Invariant(
                $"[0 0 {widthPt:0.###} {heightPt:0.###}]");

            WriteObject(output, offsets, pageId,
                $"<< /Type /Page /Parent 2 0 R /MediaBox {mediaBox} "
                + $"/Resources << /XObject << /Im0 {imageId} 0 R >> >> "
                + $"/Contents {contentId} 0 R >>");

            // 内容流：把图像铺满整页（cm 变换 + Do 绘制）
            var content = FormattableString.Invariant(
                $"q\n{widthPt:0.###} 0 0 {heightPt:0.###} 0 0 cm\n/Im0 Do\nQ\n");
            WriteStreamObject(output, offsets, contentId,
                Encoding.ASCII.GetBytes(content), extraDictionary: null);

            // 图像 XObject
            WriteStreamObject(output, offsets, imageId, image.Bytes,
                $"/Type /XObject /Subtype /Image /Width {image.Width} /Height {image.Height} "
                + "/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode");
        }

        // ④ 交叉引用表
        var xrefOffset = output.Position;
        var objectCount = offsets.Count;   // 含空位

        // PDF 1.4 的传统 xref 偏移字段只有十位。
        if (xrefOffset > 9_999_999_999L)
            throw new IOException("PDF 超出传统交叉引用表的大小范围，请分组合成。");

        WriteAscii(output, $"xref\n0 {objectCount}\n");
        WriteAscii(output, "0000000000 65535 f \n");

        for (var i = 1; i < objectCount; i++)
        {
            WriteAscii(output, $"{offsets[i]:D10} 00000 n \n");
        }

        WriteAscii(output,
            $"trailer\n<< /Size {objectCount} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");

    }

    // ───────────────────────────── 底层写入 ─────────────────────────────

    private static void WriteObject(Stream output, List<long> offsets, int id, string body)
    {
        // offsets 必须按对象号顺序填，中间补齐缺号
        while (offsets.Count <= id)
        {
            offsets.Add(0);
        }

        offsets[id] = output.Position;
        WriteAscii(output, $"{id} 0 obj\n{body}\nendobj\n");
    }

    private static void WriteStreamObject(
        Stream output, List<long> offsets, int id, ReadOnlySpan<byte> data, string? extraDictionary)
    {
        while (offsets.Count <= id)
        {
            offsets.Add(0);
        }

        offsets[id] = output.Position;

        var dictionary = extraDictionary is null
            ? $"<< /Length {data.Length} >>"
            : $"<< /Length {data.Length} {extraDictionary} >>";

        WriteAscii(output, $"{id} 0 obj\n{dictionary}\nstream\n");
        output.Write(data);
        WriteAscii(output, "\nendstream\nendobj\n");
    }

    private static void WriteAscii(Stream output, string text)
        => output.Write(Encoding.ASCII.GetBytes(text));

    // ───────────────────────────── JPEG 编码 ─────────────────────────────

    private sealed record EncodedImage(byte[] Bytes, int Width, int Height);

    /// <summary>
    /// 把任意 BitmapSource 编码成 JPEG 字节。
    ///
    /// 源图带 alpha 时先铺白底：JPEG 没有 alpha 通道，
    /// 直接编码会把透明像素当黑色，用户会拿到一张半黑的图。
    /// </summary>
    private static EncodedImage EncodeJpeg(BitmapSource frame)
    {
        var source = ImageConverter.PrepareForEncoding(frame, ImageTargetFormat.Jpeg);
        if (source.Format != PixelFormats.Bgr24)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);

        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(source));

        using var buffer = new MemoryStream();
        encoder.Save(buffer);

        return new EncodedImage(buffer.ToArray(), source.PixelWidth, source.PixelHeight);
    }
}
