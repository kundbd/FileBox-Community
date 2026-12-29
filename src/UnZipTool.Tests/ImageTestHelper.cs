using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UnZipTool.Tests;

/// <summary>
/// 测试用的图片生成与读取工具。
///
/// 生成的是**彩色渐变 + 可选透明**的图，不是纯色：
/// 纯色图压缩后特征太弱，无法区分"真的转码了"和"输出了一张空图"。
/// </summary>
internal static class ImageTestHelper
{
    /// <summary>写一张测试 PNG。</summary>
    /// <param name="path">输出路径。</param>
    /// <param name="width">宽。</param>
    /// <param name="height">高。</param>
    /// <param name="withAlpha">是否带透明像素（左上角四分之一透明）。</param>
    public static void WritePng(string path, int width, int height, bool withAlpha)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = y * stride + x * 4;

                // 渐变：让压缩算法有东西可压，也让"转码是否发生"可观测
                pixels[i + 0] = (byte)(x * 255 / Math.Max(1, width));    // B
                pixels[i + 1] = (byte)(y * 255 / Math.Max(1, height));   // G
                pixels[i + 2] = (byte)((x + y) * 255 / Math.Max(1, width + height)); // R
                pixels[i + 3] = 255;                                      // A

                if (withAlpha && x < width / 2 && y < height / 2)
                {
                    pixels[i + 3] = 0;   // 左上角透明
                }
            }
        }

        var bitmap = BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>读回图片的尺寸与格式。</summary>
    public static (int Width, int Height, string Format) ReadInfo(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        var decoder = BitmapDecoder.Create(
            stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        var frame = decoder.Frames[0];
        return (frame.PixelWidth, frame.PixelHeight, frame.Format.ToString());
    }

    /// <summary>读回第一帧的像素（用于验证内容是否真的写进去了）。</summary>
    public static byte[] ReadPixels(string path, out int width, out int height)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        var decoder = BitmapDecoder.Create(
            stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        var frame = decoder.Frames[0];
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

        width = converted.PixelWidth;
        height = converted.PixelHeight;

        var stride = width * 4;
        var buffer = new byte[stride * height];
        converted.CopyPixels(buffer, stride, 0);

        return buffer;
    }
}
