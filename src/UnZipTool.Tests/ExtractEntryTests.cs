using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 「解压单个条目」的测试（双击预览功能的基础）。
///
/// 与整包解压共用同一套两层策略（随机访问 → 流式兜底），
/// 所以这里**必须覆盖压缩 tar**（.tar.gz 等）—— 那是随机访问 API 看不到内层条目的
/// 唯一一类格式，也是这个功能最容易出错的地方。
///
/// 用 ArchiveCreateService 造包，走「自己压 → 自己单条目解」的往返验证。
/// </summary>
public sealed class ExtractEntryTests : IDisposable
{
    private readonly string _root;
    private readonly ArchiveCreateService _creator = new();
    private readonly ArchiveService _service = new();

    public ExtractEntryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-entry-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不影响测试结论
        }
    }

    /// <summary>造源目录：a.txt(500 字节 A) / b.txt(300 字节 B) / sub/c.txt(200 字节 C)</summary>
    private string MakeSourceTree()
    {
        var root = Path.Combine(_root, "项目");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "a.txt"), new string('A', 500));
        File.WriteAllText(Path.Combine(root, "b.txt"), new string('B', 300));
        File.WriteAllText(Path.Combine(root, "sub", "c.txt"), new string('C', 200));
        return root;
    }

    private async Task<string> MakeArchiveAsync(ArchiveWriteFormat format)
    {
        var source = MakeSourceTree();
        var dest = Path.Combine(_root, "packed" + ArchiveWriteFormats.Extension(format));

        var result = await _creator.CreateAsync(new ArchiveCreateOptions([source], dest, format));
        Assert.Equal(3, result.EntryCount);

        // 清掉源目录，确保后面读到的内容只能来自压缩包
        Directory.Delete(source, recursive: true);
        return dest;
    }

    /// <summary>
    /// 在包内条目里找文件名匹配的那一个，返回它的 Key（原样，用于传给解压方法）。
    ///
    /// **不要假设路径分隔符**：实测同一台机器上，
    ///   · PowerShell 的 Compress-Archive 写的包里是 `sub\c.txt`（反斜杠）
    ///   · SharpCompress 的 ZipWriter 写的是 `sub/c.txt`（正斜杠）
    /// 所以比对时必须把两种分隔符都归一化，否则测试会因打包方式不同而假失败。
    /// </summary>
    private string FindEntryKey(string archivePath, string relativePath)
    {
        static string Normalize(string p) => p.Replace('\\', '/');

        var wanted = Normalize(relativePath);
        var entries = _service.OpenArchive(archivePath);

        var match = entries.FirstOrDefault(
            e => Normalize(e.FileName).EndsWith(wanted, StringComparison.Ordinal));

        Assert.NotNull(match);
        return match!.FileName;
    }

    // ═════════════ 各格式（含压缩 tar，走流式路径） ═════════════

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip)]
    [InlineData(ArchiveWriteFormat.Tar)]
    [InlineData(ArchiveWriteFormat.TarGz)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    public async Task 能解出包内指定的单个条目(ArchiveWriteFormat format)
    {
        var archive = await MakeArchiveAsync(format);
        var key = FindEntryKey(archive, "a.txt");
        var dest = Path.Combine(_root, "out", "a.txt");

        await _service.ExtractEntryAsync(archive, key, dest);

        Assert.True(File.Exists(dest), $"未解出条目：{dest}");
        Assert.Equal(500, new FileInfo(dest).Length);
        Assert.Equal(new string('A', 500), await File.ReadAllTextAsync(dest));
    }

    [Fact]
    public async Task 能解出子目录里的条目()
    {
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var key = FindEntryKey(archive, "sub/c.txt");
        var dest = Path.Combine(_root, "out", "c.txt");

        await _service.ExtractEntryAsync(archive, key, dest);

        Assert.Equal(new string('C', 200), await File.ReadAllTextAsync(dest));
    }

    [Fact]
    public async Task 目标目录不存在时自动创建()
    {
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var key = FindEntryKey(archive, "b.txt");
        var dest = Path.Combine(_root, "深", "层", "目录", "b.txt");

        await _service.ExtractEntryAsync(archive, key, dest);

        Assert.True(File.Exists(dest));
        Assert.Equal(300, new FileInfo(dest).Length);
    }

    // ═════════════ 只解一个，不碰其他条目 ═════════════

    [Fact]
    public async Task 只写出被请求的条目_不产生其他文件()
    {
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var key = FindEntryKey(archive, "a.txt");
        var outDir = Path.Combine(_root, "only-one");
        var dest = Path.Combine(outDir, "a.txt");

        await _service.ExtractEntryAsync(archive, key, dest);

        var files = Directory.GetFiles(outDir, "*", SearchOption.AllDirectories);
        Assert.Single(files);
        Assert.Equal("a.txt", Path.GetFileName(files[0]));
    }

    // ═════════════ 错误路径 ═════════════

    [Fact]
    public async Task 条目不存在时抛特定异常()
    {
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var dest = Path.Combine(_root, "out", "missing.txt");

        var ex = await Assert.ThrowsAsync<ArchiveEntryNotFoundException>(
            () => _service.ExtractEntryAsync(archive, "根本不存在的条目.txt", dest));

        Assert.Contains("找不到条目", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 压缩包不存在时抛文件未找到()
    {
        var dest = Path.Combine(_root, "out", "x.txt");

        await Assert.ThrowsAsync<ArchiveFileNotFoundException>(
            () => _service.ExtractEntryAsync(Path.Combine(_root, "没有这个包.zip"), "a.txt", dest));
    }

    [Fact]
    public async Task 条目名大小写不同_视为不同条目()
    {
        // 压缩包内路径区分大小写，比对必须用 Ordinal
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var key = FindEntryKey(archive, "a.txt");
        var upper = key.ToUpperInvariant();

        if (upper == key)
        {
            return; // 该条目名本来就全是可大写化的字符，本用例无意义
        }

        await Assert.ThrowsAsync<ArchiveEntryNotFoundException>(
            () => _service.ExtractEntryAsync(archive, upper, Path.Combine(_root, "out", "A.TXT")));
    }

    [Fact]
    public async Task 取消令牌在开始前触发_不写出文件()
    {
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var key = FindEntryKey(archive, "a.txt");
        var dest = Path.Combine(_root, "out", "cancelled.txt");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _service.ExtractEntryAsync(archive, key, dest, cts.Token));

        Assert.False(File.Exists(dest), "取消后不应留下输出文件");
    }

    // ═════════════ 只解压指定若干条目 ═════════════

    [Fact]
    public async Task 只解压指定条目_其余不落盘()
    {
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var a = FindEntryKey(archive, "a.txt");
        var b = FindEntryKey(archive, "b.txt");
        var dest = Path.Combine(_root, "selected");

        await _service.ExtractEntriesAsync(archive, dest, [a, b]);

        var files = Directory.GetFiles(dest, "*", SearchOption.AllDirectories)
            .Select(static path => Path.GetFileName(path)!)
            .OrderBy(static n => n)
            .ToArray();

        Assert.Equal(["a.txt", "b.txt"], files);
    }

    [Fact]
    public async Task 解压指定条目时保留子目录结构()
    {
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var nested = FindEntryKey(archive, "sub/c.txt");
        var dest = Path.Combine(_root, "selected-nested");

        await _service.ExtractEntriesAsync(archive, dest, [nested]);

        var found = Directory.GetFiles(dest, "*", SearchOption.AllDirectories);
        Assert.Single(found);
        Assert.Equal("c.txt", Path.GetFileName(found[0]));
        // 子目录要保留，否则同名文件会互相覆盖
        Assert.Contains("sub", found[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task 压缩tar也能只解指定条目()
    {
        // 压缩 tar 走的是流式路径，与随机访问 API 是两套实现 —— 必须单独覆盖
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.TarGz);
        var key = FindEntryKey(archive, "b.txt");
        var dest = Path.Combine(_root, "selected-targz");

        await _service.ExtractEntriesAsync(archive, dest, [key]);

        var found = Directory.GetFiles(dest, "*", SearchOption.AllDirectories);
        Assert.Single(found);
        Assert.Equal(300, new FileInfo(found[0]).Length);
    }

    [Fact]
    public async Task 包内不存在的条目名被忽略而不报错()
    {
        // 界面上的列表可能是几分钟前加载的，期间压缩包被外部改过很正常；
        // 为这个报错会让用户莫名其妙
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var real = FindEntryKey(archive, "a.txt");
        var dest = Path.Combine(_root, "partial");

        await _service.ExtractEntriesAsync(archive, dest, [real, "根本不存在的.txt"]);

        var found = Directory.GetFiles(dest, "*", SearchOption.AllDirectories);
        Assert.Single(found);
        Assert.Equal("a.txt", Path.GetFileName(found[0]));
    }

    [Fact]
    public async Task 空的条目集合不产生任何文件也不报错()
    {
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var dest = Path.Combine(_root, "empty-selection");

        await _service.ExtractEntriesAsync(archive, dest, []);

        Assert.False(Directory.Exists(dest) && Directory.GetFiles(dest).Length > 0);
    }

    [Fact]
    public async Task 条目名大小写不同不算匹配()
    {
        var archive = await MakeArchiveAsync(ArchiveWriteFormat.Zip);
        var key = FindEntryKey(archive, "a.txt");
        var upper = key.ToUpperInvariant();

        if (upper == key)
        {
            return;
        }

        var dest = Path.Combine(_root, "case-mismatch");
        await _service.ExtractEntriesAsync(archive, dest, [upper]);

        Assert.False(Directory.Exists(dest) && Directory.GetFiles(dest).Length > 0);
    }

    // ═════════════ 与文件名编码功能的协同 ═════════════

    [Fact]
    public async Task GBK文件名的条目能按名解出()
    {
        // 回归：条目名解码（见 ArchiveTextEncoding）与单条目解压必须一致 ——
        // 列表里显示的名字，就是要传给 ExtractEntryAsync 的那个名字。
        var zip = Path.Combine(_root, "gbk.zip");
        File.WriteAllBytes(zip, ZipTestBuilder.Build("中文文档.txt", "内容 test"));

        var entries = _service.OpenArchive(zip);
        Assert.Equal("中文文档.txt", entries[0].FileName);

        var dest = Path.Combine(_root, "out", "中文文档.txt");
        await _service.ExtractEntryAsync(zip, entries[0].FileName, dest);

        Assert.True(File.Exists(dest));
        Assert.Equal("内容 test", await File.ReadAllTextAsync(dest));
    }
}
