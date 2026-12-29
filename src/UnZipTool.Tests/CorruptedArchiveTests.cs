using System.IO.Compression;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 损坏压缩包的报错文案。
///
/// ## 为什么单独测这个
///
/// 第三方对比测试报告发现：**损坏的 zip 会被报成「不支持的压缩包格式」** ——
/// 那等于告诉用户"你这个文件格式我们不支持"，而真实情况是"文件是 zip，但坏了"。
///
/// 两者对用户的下一步动作指引完全不同：
///
///   · 不支持格式 → 换个软件试试
///   · 已损坏     → 重新下载 / 找原始文件
///
/// 所以文案错会把人引到错误的方向上。
///
/// ## 顺带修掉的一个更严重的问题
///
/// 排查时实测发现：**截断 / 损坏的 zip 抛的是 SharpCompress 的
/// <c>ArchiveException</c>**，它既不继承 <c>InvalidFormatException</c>
/// 也不是 <c>IOException</c>，原来的 catch 全都不匹配 ——
/// 于是英文技术信息（"Failed to locate the Zip Header"）直接漏到界面上。
/// 现在所有 catch 块都有 <c>ArchiveException</c> 兜底。
/// </summary>
public sealed class CorruptedArchiveTests : IDisposable
{
    private readonly string _root;
    private readonly ArchiveService _service = new();

    public CorruptedArchiveTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-corrupt-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>造一个正常 zip。</summary>
    private string MakeValidZip(string name)
    {
        var src = Path.Combine(_root, "src-" + name);
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "a.txt"), new string('x', 20000));
        File.WriteAllText(Path.Combine(src, "b.txt"), new string('y', 20000));

        var zip = Path.Combine(_root, name);
        ZipFile.CreateFromDirectory(src, zip);
        return zip;
    }

    // ─────────────────────────────────────────────────────────────
    // 各种损坏方式。分开造是因为它们会走到 SharpCompress 的不同代码路径，
    // 抛出的异常类型也不同 —— 只测一种会漏掉。
    // ─────────────────────────────────────────────────────────────

    private string MakeEmptyZip()
    {
        var path = Path.Combine(_root, "empty.zip");
        File.WriteAllBytes(path, []);
        return path;
    }

    private string MakeTextFileNamedZip()
    {
        var path = Path.Combine(_root, "actually-text.zip");
        File.WriteAllText(path, "这不是压缩包，只是一段文字。");
        return path;
    }

    /// <summary>末尾中央目录被破坏 —— ZIP 的目录在文件尾部，这是最致命的一种。</summary>
    private string MakeZipWithBrokenCentralDirectory()
    {
        var zip = MakeValidZip("broken-end.zip");
        var bytes = File.ReadAllBytes(zip);
        for (var i = bytes.Length - 22; i < bytes.Length; i++) { bytes[i] = 0xFF; }
        File.WriteAllBytes(zip, bytes);
        return zip;
    }

    private string MakeTruncatedZip()
    {
        var zip = MakeValidZip("truncated.zip");
        var bytes = File.ReadAllBytes(zip);
        File.WriteAllBytes(zip, bytes[..(bytes.Length / 2)]);
        return zip;
    }

    private string MakeRandomZip()
    {
        var path = Path.Combine(_root, "random.zip");
        var bytes = new byte[4096];
        new Random(1).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // ─────────────────────────────────────────────────────────────
    // 断言
    // ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("空文件")]
    [InlineData("纯文本")]
    [InlineData("末尾损坏")]
    [InlineData("截断")]
    [InlineData("随机内容")]
    public void 损坏的包一律报损坏而不是格式不支持(string kind)
    {
        var path = kind switch
        {
            "空文件" => MakeEmptyZip(),
            "纯文本" => MakeTextFileNamedZip(),
            "末尾损坏" => MakeZipWithBrokenCentralDirectory(),
            "截断" => MakeTruncatedZip(),
            _ => MakeRandomZip(),
        };

        var ex = Record.Exception(() => _service.OpenArchive(path));

        Assert.NotNull(ex);

        // 核心断言①：必须是我们自己的异常类型 ——
        // 不能把 SharpCompress 的原始异常（英文技术信息）漏给界面
        Assert.IsAssignableFrom<ArchiveServiceException>(ex);

        // 核心断言②：不能报"格式不支持" —— 用户给的是 .zip，而我们支持 zip
        Assert.False(
            ex is UnsupportedFormatException,
            $"{kind} 的 zip 被报成了「格式不支持」：{ex.GetType().Name}／{ex.Message}");

        Assert.IsType<CorruptedArchiveException>(ex);
    }

    [Fact]
    public void 真正不支持的扩展名才报格式不支持()
    {
        // 上面那条的对照：只有扩展名本身不在支持列表里，才该说"不支持的压缩包格式"
        var path = Path.Combine(_root, "note.txt");
        File.WriteAllText(path, "hello");

        var ex = Record.Exception(() => _service.OpenArchive(path));

        Assert.IsType<UnsupportedFormatException>(ex);
    }

    [Fact]
    public void 文件不存在时报的是文件不存在()
    {
        var ex = Record.Exception(() => _service.OpenArchive(Path.Combine(_root, "nope.zip")));

        Assert.IsType<ArchiveFileNotFoundException>(ex);
    }

    [Fact]
    public async Task 截断的包走解压路径也报损坏()
    {
        // 打开列表和解压是两套代码路径（各有自己的 catch 块），都要覆盖
        var path = MakeTruncatedZip();
        var dest = Path.Combine(_root, "out");

        var ex = await Record.ExceptionAsync(() => _service.ExtractToDirectoryAsync(path, dest));

        Assert.NotNull(ex);
        Assert.IsAssignableFrom<ArchiveServiceException>(ex);
        Assert.False(
            ex is UnsupportedFormatException,
            $"解压截断的 zip 被报成了「格式不支持」：{ex.GetType().Name}／{ex.Message}");
    }

    [Fact]
    public void 头部魔数损坏但中央目录完好时仍然能列出条目()
    {
        // ─────────────────────────────────────────────────────────
        // 这条记录一个**反直觉但正确**的行为，防止以后被"修坏"。
        //
        // ZIP 的中央目录在文件**末尾**，列出条目靠的是它，不是文件头的
        // PK 魔数。所以头部被破坏的 zip 依然能列出内容 —— 这是好事：
        // 用户至少能看到里面有什么。真正会失败的是**解压**（要读本地文件头）。
        //
        // 我第一版测试断言这里应该抛异常，结果是错的 —— 实测才发现。
        // ─────────────────────────────────────────────────────────
        var zip = MakeValidZip("broken-header.zip");
        var bytes = File.ReadAllBytes(zip);
        bytes[0] = bytes[1] = bytes[2] = bytes[3] = 0xFF;
        File.WriteAllBytes(zip, bytes);

        var entries = _service.OpenArchive(zip);

        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public void 正常的包不受影响()
    {
        var entries = _service.OpenArchive(MakeValidZip("normal.zip"));
        Assert.Equal(2, entries.Count);
    }
}
