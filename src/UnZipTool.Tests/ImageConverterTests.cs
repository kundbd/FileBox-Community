using System.IO;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 图片转换测试。
///
/// 这是**本机自带能力**（靠 Windows 的 WPF 编解码器），所以可以完整跑真实转换，
/// 不需要任何外部引擎 —— 与文档转换不同。
///
/// 判据和压缩一样必须走往返：转出来的文件要能被重新读回，
/// 而且像素尺寸 / 内容特征符合预期。只看"文件存在且非空"会漏掉
/// "转出来是一张全黑图"这类问题。
/// </summary>
public sealed class ImageConverterTests : IDisposable
{
    private readonly string _dir;
    private readonly ImageConverter _converter = new();

    public ImageConverterTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "uzt-img-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不影响结论
        }
    }

    private string Path_(string name) => Path.Combine(_dir, name);

    /// <summary>造一张彩条测试图并写成 PNG。</summary>
    private string MakePng(string name = "source.png", int width = 120, int height = 80, bool withAlpha = false)
    {
        var path = Path_(name);
        ImageTestHelper.WritePng(path, width, height, withAlpha);
        return path;
    }

    // ───────────────────────── 各格式往返 ─────────────────────────

    [Theory]
    [InlineData(ImageTargetFormat.Png, ".png")]
    [InlineData(ImageTargetFormat.Jpeg, ".jpg")]
    [InlineData(ImageTargetFormat.Bmp, ".bmp")]
    [InlineData(ImageTargetFormat.Gif, ".gif")]
    [InlineData(ImageTargetFormat.Tiff, ".tif")]
    public void 每种格式都能转出来并被读回(ImageTargetFormat format, string ext)
    {
        var source = MakePng();
        var dest = Path_("out" + ext);

        var result = _converter.Convert(new ImageConvertOptions(source, dest, format));

        Assert.True(File.Exists(dest), $"{format} 未生成输出文件");
        Assert.True(result.DestinationBytes > 0);
        Assert.Equal(120, result.PixelWidth);
        Assert.Equal(80, result.PixelHeight);

        // 读回确认真是图片（而不是一段无意义的字节）
        var reread = ImageTestHelper.ReadInfo(dest);
        Assert.Equal(120, reread.Width);
        Assert.Equal(80, reread.Height);
    }

    [Fact]
    public void 转换不会修改原图尺寸()
    {
        var source = MakePng(width: 333, height: 111);
        var dest = Path_("samesize.png");

        var result = _converter.Convert(new ImageConvertOptions(source, dest, ImageTargetFormat.Png));

        Assert.Equal(333, result.PixelWidth);
        Assert.Equal(111, result.PixelHeight);
    }

    // ───────────────────────── 质量与体积 ─────────────────────────

    [Fact]
    public void JPEG质量越低体积越小()
    {
        // 质量控制是图片转换最实际的需求，必须真的生效
        var source = MakePng(width: 400, height: 300, withAlpha: false);
        var high = Path_("high.jpg");
        var low = Path_("low.jpg");

        _converter.Convert(new ImageConvertOptions(source, high, ImageTargetFormat.Jpeg, Quality: 95));
        _converter.Convert(new ImageConvertOptions(source, low, ImageTargetFormat.Jpeg, Quality: 20));

        Assert.True(new FileInfo(low).Length < new FileInfo(high).Length,
            $"低质量({new FileInfo(low).Length}) 应小于高质量({new FileInfo(high).Length})");
    }

    [Fact]
    public void 质量值越界被夹到合法区间而不是抛异常()
    {
        var source = MakePng();

        // 用户可能从配置里传进奇怪的值，不该崩
        _converter.Convert(new ImageConvertOptions(source, Path_("q0.jpg"), ImageTargetFormat.Jpeg, Quality: 0));
        _converter.Convert(new ImageConvertOptions(source, Path_("q999.jpg"), ImageTargetFormat.Jpeg, Quality: 999));

        Assert.True(File.Exists(Path_("q0.jpg")));
        Assert.True(File.Exists(Path_("q999.jpg")));
    }

    [Fact]
    public void PNG转BMP体积显著变大()
    {
        // BMP 无压缩，这个关系可以用来确认真的按目标格式编码了，
        // 而不是"不管选什么都输出 PNG"
        var source = MakePng(width: 200, height: 200);
        var png = Path_("again.png");
        var bmp = Path_("big.bmp");

        _converter.Convert(new ImageConvertOptions(source, png, ImageTargetFormat.Png));
        _converter.Convert(new ImageConvertOptions(source, bmp, ImageTargetFormat.Bmp));

        Assert.True(new FileInfo(bmp).Length > new FileInfo(png).Length * 3,
            "BMP 应远大于 PNG");
    }

    // ───────────────────────── 透明通道 ─────────────────────────

    [Fact]
    public void 带透明的图转JPEG不报错且不产生空文件()
    {
        // JPEG 没有 alpha。不铺白底会得到透明区域变黑的图；
        // 这里先确认不崩、有产出
        var source = MakePng(withAlpha: true);
        var dest = Path_("from-alpha.jpg");

        var result = _converter.Convert(new ImageConvertOptions(source, dest, ImageTargetFormat.Jpeg));

        Assert.True(result.DestinationBytes > 0);
        Assert.True(ImageTestHelper.ReadInfo(dest).Width > 0);
    }

    [Theory]
    [InlineData(ImageTargetFormat.Png, true)]
    [InlineData(ImageTargetFormat.Tiff, true)]
    [InlineData(ImageTargetFormat.Jpeg, false)]
    [InlineData(ImageTargetFormat.Bmp, false)]
    [InlineData(ImageTargetFormat.Gif, false)]
    public void 透明支持能力标注正确(ImageTargetFormat format, bool expected)
    {
        Assert.Equal(expected, ImageFormats.SupportsTransparency(format));
    }

    // ───────────────────────── 缩放 ─────────────────────────

    [Fact]
    public void 按最大宽度等比缩小()
    {
        var source = MakePng(width: 400, height: 200);
        var dest = Path_("w200.png");

        var result = _converter.Convert(new ImageConvertOptions(
            source, dest, ImageTargetFormat.Png, MaxWidth: 200));

        Assert.Equal(200, result.PixelWidth);
        Assert.Equal(100, result.PixelHeight);   // 等比
    }

    [Fact]
    public void 同时给宽高时按较小比例适配()
    {
        var source = MakePng(width: 400, height: 200);
        var dest = Path_("box.png");

        // 限成 100x150：宽度比例 0.25，高度比例 0.75 → 取 0.25
        var result = _converter.Convert(new ImageConvertOptions(
            source, dest, ImageTargetFormat.Png, MaxWidth: 100, MaxHeight: 150));

        Assert.Equal(100, result.PixelWidth);
        Assert.Equal(50, result.PixelHeight);
    }

    [Fact]
    public void 不放大图片()
    {
        // 放大只会更糊、体积更大，没有意义。这条防的是"用户填了个大数字，图被拉大"
        var source = MakePng(width: 100, height: 50);
        var dest = Path_("nolarger.png");

        var result = _converter.Convert(new ImageConvertOptions(
            source, dest, ImageTargetFormat.Png, MaxWidth: 9999));

        Assert.Equal(100, result.PixelWidth);
        Assert.Equal(50, result.PixelHeight);
    }

    // ───────────────────────── PDF 输出 ─────────────────────────

    [Fact]
    public void 单张图可转成合法PDF()
    {
        var source = MakePng();
        var dest = Path_("single.pdf");

        _converter.Convert(new ImageConvertOptions(source, dest, ImageTargetFormat.Pdf));

        var bytes = File.ReadAllBytes(dest);
        var head = System.Text.Encoding.ASCII.GetString(bytes, 0, 8);
        var tail = System.Text.Encoding.ASCII.GetString(bytes, bytes.Length - 8, 8);

        Assert.StartsWith("%PDF-", head);
        Assert.Contains("%%EOF", tail);
    }

    [Fact]
    public void 多张图合成PDF每张一页()
    {
        var sources = new[]
        {
            MakePng("a.png", 100, 60),
            MakePng("b.png", 80, 90),
            MakePng("c.png", 120, 40),
        };
        var dest = Path_("merged.pdf");

        var result = _converter.MergeToPdf(sources, dest);

        var content = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(dest));
        var pageCount = System.Text.RegularExpressions.Regex.Matches(content, @"/Type\s*/Page[^s]").Count;

        Assert.Equal(3, pageCount);
        Assert.StartsWith("%PDF-", content);
        Assert.Contains("%%EOF", content);
        Assert.True(result.DestinationBytes > 0);
    }

    [Fact]
    public void 合成PDF时单页尺寸按各自图片计算()
    {
        var sources = new[]
        {
            MakePng("wide.png", 200, 100),
            MakePng("tall.png", 100, 200),
        };
        var dest = Path_("mixed.pdf");

        _converter.MergeToPdf(sources, dest);

        var content = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(dest));

        // 200px @96dpi = 150pt；100px = 75pt
        Assert.Contains("150", content);
        Assert.Contains("75", content);
    }

    [Fact]
    public void 合成PDF时空列表报错()
    {
        Assert.Throws<ArchiveServiceException>(() =>
            _converter.MergeToPdf([], Path_("empty.pdf")));
    }

    [Fact]
    public void 合成PDF时源文件缺失报错并指出文件名()
    {
        var ex = Assert.Throws<ArchiveServiceException>(() =>
            _converter.MergeToPdf([Path_("没有这个.png")], Path_("x.pdf")));

        Assert.Contains("没有这个.png", ex.Message);
    }

    // ───────────────────────── 错误分支 ─────────────────────────

    [Fact]
    public void 源文件不存在时报错()
    {
        var ex = Assert.Throws<ArchiveServiceException>(() =>
            _converter.Convert(new ImageConvertOptions(
                Path_("missing.png"), Path_("out.png"), ImageTargetFormat.Png)));

        Assert.Contains("找不到图片", ex.Message);
    }

    [Fact]
    public void 非图片文件被拒绝()
    {
        var notImage = Path_("readme.txt");
        File.WriteAllText(notImage, "这不是图片");

        var ex = Assert.Throws<ArchiveServiceException>(() =>
            _converter.Convert(new ImageConvertOptions(notImage, Path_("x.png"), ImageTargetFormat.Png)));

        Assert.Contains(".txt", ex.Message);
    }

    [Fact]
    public void 伪装成图片的坏文件给出可读提示()
    {
        // 扩展名对但内容不是图片 —— 用户最常见的"图片打不开"场景
        var fake = Path_("broken.png");
        File.WriteAllText(fake, "这不是真的 PNG 内容");

        var ex = Assert.Throws<ArchiveServiceException>(() =>
            _converter.Convert(new ImageConvertOptions(fake, Path_("x.jpg"), ImageTargetFormat.Jpeg)));

        Assert.Contains("broken.png", ex.Message);
    }

    [Fact]
    public void 输出目录不存在时自动创建()
    {
        var source = MakePng();
        var dest = Path_(Path.Combine("深", "层", "目录", "out.png"));

        _converter.Convert(new ImageConvertOptions(source, dest, ImageTargetFormat.Png));

        Assert.True(File.Exists(dest));
    }

    [Fact]
    public void 可就地覆盖源文件()
    {
        // 这是"转完覆盖原文件"的真实需求。默认的延迟加载会锁住文件导致失败，
        // 所以转换器要先保存独立的首帧副本，再提交新文件。
        var source = MakePng("inplace.png");
        var beforeSize = new FileInfo(source).Length;

        var result = _converter.Convert(new ImageConvertOptions(
            source, source, ImageTargetFormat.Jpeg));

        Assert.True(File.Exists(source));
        Assert.True(result.DestinationBytes > 0);
        Assert.Equal(beforeSize, result.SourceBytes);
        Assert.NotEqual(beforeSize, result.DestinationBytes);   // 确实被换掉了
        Assert.Equal(120, ImageTestHelper.ReadInfo(source).Width);
    }

    // ───────────────────────── 能力查询 ─────────────────────────

    [Fact]
    public void 可读格式判断不看大小写()
    {
        Assert.True(_converter.CanRead(@"C:\x\照片.JPG"));
        Assert.True(_converter.CanRead(@"C:\x\图.PNG"));
        Assert.False(_converter.CanRead(@"C:\x\文档.docx"));
        Assert.False(_converter.CanRead(@"C:\x\包.zip"));
    }

    [Fact]
    public void 每个目标格式都有扩展名与显示名()
    {
        foreach (var format in ImageFormats.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(ImageFormats.Extension(format)));
            Assert.False(string.IsNullOrWhiteSpace(ImageFormats.DisplayName(format)));
        }
    }

    [Fact]
    public void 只有JPEG被标记为有损()
    {
        foreach (var format in ImageFormats.All)
        {
            Assert.Equal(format == ImageTargetFormat.Jpeg, ImageFormats.IsLossy(format));
        }
    }

    [Fact]
    public void 结果摘要包含尺寸与体积变化()
    {
        var source = MakePng(width: 50, height: 50);
        var dest = Path_("desc.png");

        var result = _converter.Convert(new ImageConvertOptions(source, dest, ImageTargetFormat.Png));
        var text = result.Describe();

        Assert.Contains("50×50", text);
        Assert.Contains("desc.png", text);
    }

    [Fact]
    public void 后一张图片损坏时保留旧PDF并清理暂存文件()
    {
        var good = MakePng("例子 # ① 🧰.png");
        var bad = Path_("损坏.png");
        var pdf = Path_("旧版.pdf");
        File.WriteAllText(bad, "invalid image");
        File.WriteAllText(pdf, "original");

        Assert.Throws<ArchiveServiceException>(() => _converter.MergeToPdf([good, bad], pdf));
        Assert.Equal("original", File.ReadAllText(pdf));
        Assert.Empty(Directory.GetDirectories(_dir, ".filebox-*"));

        var result = _converter.MergeToPdf([good, good], pdf);
        Assert.True(result.DestinationBytes > 0);
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(pdf), 0, 5));
    }

    [Fact]
    public void 目标被占用时原文件完整且释放后可重试()
    {
        var source = MakePng();
        var output = Path_("已有.jpg");
        File.WriteAllText(output, "valuable");
        var request = new ImageConvertOptions(source, output, ImageTargetFormat.Jpeg);
        using (File.Open(output, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<ArchiveServiceException>(() => _converter.Convert(request));

        Assert.Equal("valuable", File.ReadAllText(output));
        Assert.Empty(Directory.GetDirectories(_dir, ".filebox-*"));
        Assert.True(_converter.Convert(request).DestinationBytes > 0);
        Assert.Equal(120, ImageTestHelper.ReadInfo(output).Width);
    }

    [Fact]
    public void 取消不覆盖图片或PDF()
    {
        var source = MakePng();
        var token = new CancellationToken(true);
        var before = File.ReadAllBytes(source);
        var pdf = Path_("取消.pdf");
        IImageConverter converter = _converter;
        Assert.ThrowsAny<OperationCanceledException>(() =>
            converter.Convert(new ImageConvertOptions(source, source, ImageTargetFormat.Jpeg), token));
        Assert.ThrowsAny<OperationCanceledException>(() => converter.MergeToPdf([source], pdf, token));
        Assert.Equal(before, File.ReadAllBytes(source));
        Assert.False(File.Exists(pdf));
        Assert.Empty(Directory.GetDirectories(_dir, ".filebox-*"));
    }

    [Fact]
    public void 合并中途取消不留下部分PDF()
    {
        var source = MakePng();
        var result = Path_("多页.pdf");
        using var cts = new CancellationTokenSource();
        var pages = new CancelOnSecondPage(source, cts);
        Assert.ThrowsAny<OperationCanceledException>(() => _converter.MergeToPdf(pages, result, cts.Token));
        Assert.Equal(2, pages.Requests);
        Assert.False(File.Exists(result));
        Assert.Empty(Directory.GetDirectories(_dir, ".filebox-*"));
    }

    private sealed class CancelOnSecondPage(string source, CancellationTokenSource cts) : IReadOnlyList<string>
    {
        public int Requests { get; private set; }
        public int Count => 4;
        public string this[int index]
        {
            get
            {
                Requests++;
                if (index == 1) cts.Cancel();
                return source;
            }
        }
        public IEnumerator<string> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void 超长路径与Unicode文件名可读写()
    {
        var directory = _dir;
        while (directory.Length < 275)
            directory = Path.Combine(directory, "路径 # 空格 ① 𝄞");
        Directory.CreateDirectory(directory);
        var source = MakePng(Path.Combine(directory, "测试 雪 🌙.png"));
        var target = Path.Combine(directory, "结果 🖼.jpg");
        _converter.Convert(new ImageConvertOptions(source, target, ImageTargetFormat.Jpeg));
        Assert.Equal(120, ImageTestHelper.ReadInfo(target).Width);
        Assert.Empty(Directory.GetDirectories(directory, ".filebox-*"));
    }

    [Fact]
    public void PDF交叉引用表中的偏移量匹配所有对象()
    {
        var target = Path_("多页.pdf");
        var source = MakePng(withAlpha: true);
        _converter.MergeToPdf(Enumerable.Repeat(source, 28).ToArray(), target);
        var data = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(target));
        var start = int.Parse(data.Split("startxref\n").Last().Split('\n')[0]);
        var table = data[start..].Split('\n');
        Assert.Equal("xref", table[0]);
        Assert.Equal("0 87", table[1]);
        for (var id = 1; id < 87; id++)
        {
            var offset = int.Parse(table[id + 2][..10]);
            Assert.StartsWith($"{id} 0 obj\n", data[offset..]);
        }
    }

    [Fact]
    public void 输出目录为链接时不将结果写入目标()
    {
        var source = MakePng();
        var actual = Directory.CreateDirectory(Path_("actual")).FullName;
        var link = Path_("link");
        SmartOrganizeUndoTests.CreateDirectoryLink(link, actual);
        try
        {
            Assert.Throws<ArchiveServiceException>(() => _converter.Convert(
                new ImageConvertOptions(source, Path.Combine(link, "output.png"), ImageTargetFormat.Png)));
            Assert.Empty(Directory.GetFileSystemEntries(actual));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void 伪PDF结果不替换目标()
    {
        var source = MakePng();
        var destination = Path_("原文件.pdf");
        File.WriteAllText(destination, "keep");
        Assert.Throws<ArchiveServiceException>(() => _converter.Convert(
            new ImageConvertOptions(source, destination, ImageTargetFormat.Png)));
        Assert.Equal("keep", File.ReadAllText(destination));
        Assert.Empty(Directory.GetDirectories(_dir, ".filebox-*"));
    }
}
