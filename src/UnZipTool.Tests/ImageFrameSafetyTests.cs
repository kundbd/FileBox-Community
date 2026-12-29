using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class ImageFrameSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filebox-frames-").FullName;
    private readonly IImageConverter _converter = new ImageConverter();
    private string At(string name) => Path.Combine(_root, name);

    private static int CountFrames(string file)
    {
        using var stream = File.OpenRead(file);
        return BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Count;
    }

    [Theory]
    [InlineData(ImageTargetFormat.Tiff)]
    [InlineData(ImageTargetFormat.Gif)]
    public void 多帧拒绝覆盖原文件但允许首帧另存(ImageTargetFormat format)
    {
        var ext = ImageFormats.Extension(format);
        var source = At("原始" + ext);
        BitmapEncoder encoder = format == ImageTargetFormat.Tiff ? new TiffBitmapEncoder() : new GifBitmapEncoder();
        foreach (var pixel in new byte[][] { [0, 0, 255, 255], [255, 0, 0, 255] })
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, pixel, 4)));
        using (var stream = File.Create(source)) encoder.Save(stream);
        Assert.Equal(2, CountFrames(source));
        var before = File.ReadAllBytes(source);
        var request = new ImageConvertOptions(source, source, format) { ApprovedOutputs = OutputApproval.Capture([source]) };
        var failure = Assert.Throws<ArchiveServiceException>(() => _converter.Convert(request));
        Assert.Contains("首帧", failure.Message);
        Assert.Contains("另存", failure.Message);
        Assert.Equal(before, File.ReadAllBytes(source));

        var copy = At("首帧" + ext);
        _converter.Convert(request with { DestinationPath = copy, ApprovedOutputs = OutputApproval.Capture([copy]) });
        Assert.Equal(1, CountFrames(copy));
        Assert.Equal(ImageTestHelper.ReadPixels(source, out _, out _), ImageTestHelper.ReadPixels(copy, out _, out _));
        Assert.Equal(before, File.ReadAllBytes(source));
    }

    [Fact]
    public void 已确认的单帧依然允许就地缩小()
    {
        var source = At("单帧.png");
        ImageTestHelper.WritePng(source, 30, 40, false);
        var request = new ImageConvertOptions(source, source, ImageTargetFormat.Png, MaxHeight: 20)
            { ApprovedOutputs = OutputApproval.Capture([source]) };
        _converter.Convert(request);
        Assert.Equal(20, ImageTestHelper.ReadInfo(source).Height);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 图片与合成PDF都拒绝在用户确认后更换的目标(bool merge)
    {
        var source = At("输入.png");
        ImageTestHelper.WritePng(source, 16, 17, false);
        var target = At(merge ? "输出.pdf" : "输出.png");
        File.WriteAllText(target, "old");
        var timestamp = File.GetLastWriteTimeUtc(target);
        var approval = OutputApproval.Capture([target]);
        File.Move(target, At("old"));
        File.WriteAllText(target, "new");
        File.SetLastWriteTimeUtc(target, timestamp);

        Assert.Throws<ArchiveDestinationConflictException>(() =>
            merge ? _converter.MergeToPdf([source], target, CancellationToken.None, approval)
                : _converter.Convert(new ImageConvertOptions(source, target, ImageTargetFormat.Png)
                    { ApprovedOutputs = approval }));
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Empty(Directory.EnumerateDirectories(_root, ".filebox-*"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
