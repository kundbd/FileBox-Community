using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 压缩（打包）功能测试。
///
/// 这类功能的正确判据只有一个：**压出来的包能不能被自己的解压路径打开**。
/// 所以每个格式用例都走「压缩 → 用 ArchiveService 重新打开 → 比对条目内容」的
/// 往返验证，而不是只看文件存在、体积非零。
///
/// 用固定内容的临时目录，测试之间互不影响。
/// </summary>
public sealed class ArchiveCreateServiceTests : IDisposable
{
    private readonly string _root;
    private readonly ArchiveCreateService _creator = new();
    private readonly ArchiveService _reader = new();

    public ArchiveCreateServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-create-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 测试清理失败不影响结论
        }
    }

    private string Source(string name) => Path.Combine(_root, name);

    private string Dest(string name) => Path.Combine(_root, "out", name);

    /// <summary>造一个含子目录的源目录：a.txt / b.txt / sub/c.txt</summary>
    private string MakeSourceTree(string folderName = "项目")
    {
        var root = Source(folderName);
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "a.txt"), new string('A', 500));
        File.WriteAllText(Path.Combine(root, "b.txt"), new string('B', 300));
        File.WriteAllText(Path.Combine(root, "sub", "c.txt"), new string('C', 200));
        return root;
    }

    // ───────────────────────── 各格式往返验证 ─────────────────────────

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip)]
    [InlineData(ArchiveWriteFormat.Tar)]
    [InlineData(ArchiveWriteFormat.TarGz)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    public async Task 每个格式都能压出来并被自己解开(ArchiveWriteFormat format)
    {
        var source = MakeSourceTree();
        var dest = Dest("packed" + ArchiveWriteFormats.Extension(format));

        var result = await _creator.CreateAsync(new ArchiveCreateOptions(
            [source], dest, format));

        Assert.True(File.Exists(dest), $"{format} 未生成输出文件");
        Assert.Equal(3, result.EntryCount);
        Assert.True(result.ArchiveBytes > 0);

        // 解压路径能否认出来 —— 这是真正的判据
        var entries = _reader.OpenArchive(dest);
        Assert.Equal(3, entries.Count);
        Assert.Contains(entries, e => e.FileName.Replace('\\', '/').EndsWith("a.txt"));
        Assert.Contains(entries, e => e.FileName.Replace('\\', '/').EndsWith("sub/c.txt"));
    }

    [Fact]
    public async Task 内容往返后与原文一致()
    {
        var source = MakeSourceTree();
        var dest = Dest("roundtrip.zip");
        var expected = new string('A', 500);

        await _creator.CreateAsync(new ArchiveCreateOptions([source], dest));

        var extractDir = Path.Combine(_root, "extracted");
        await _reader.ExtractToDirectoryAsync(dest, extractDir);

        // 默认包含根目录名，所以解压后是 <extractDir>\项目\a.txt
        var extracted = Directory.GetFiles(extractDir, "a.txt", SearchOption.AllDirectories);
        Assert.Single(extracted);
        Assert.Equal(expected, File.ReadAllText(extracted[0]));
    }

    [Fact]
    public async Task 多文件来源可打进同一个包()
    {
        var dir = MakeSourceTree();
        var extra = Source("单独的文件.txt");
        File.WriteAllText(extra, "hello");
        var dest = Dest("multi.zip");

        var result = await _creator.CreateAsync(new ArchiveCreateOptions([dir, extra], dest));

        Assert.Equal(4, result.EntryCount);

        var entries = _reader.OpenArchive(dest);
        Assert.Contains(entries, e => e.FileName.EndsWith("单独的文件.txt"));
    }

    // ───────────────────────── 根目录处理 ─────────────────────────

    [Fact]
    public async Task 默认把源目录名作为顶层节点()
    {
        var source = MakeSourceTree("我的项目");
        var dest = Dest("withroot.zip");

        await _creator.CreateAsync(new ArchiveCreateOptions([source], dest, IncludeRootFolder: true));

        var entries = _reader.OpenArchive(dest);
        Assert.All(entries, e => Assert.StartsWith("我的项目", e.FileName));
    }

    [Fact]
    public async Task 可关闭顶层目录使解压后不套一层()
    {
        var source = MakeSourceTree("我的项目");
        var dest = Dest("noroot.zip");

        await _creator.CreateAsync(new ArchiveCreateOptions([source], dest, IncludeRootFolder: false));

        var entries = _reader.OpenArchive(dest);
        // 不套根目录时，条目应直接是 a.txt / sub/c.txt
        Assert.Contains(entries, e => e.FileName.Replace('\\', '/') == "a.txt");
        Assert.DoesNotContain(entries, e => e.FileName.Contains("我的项目"));
    }

    // ───────────────────────── 参数校验 ─────────────────────────

    [Fact]
    public async Task 单文件格式拒绝多文件来源()
    {
        var dir = MakeSourceTree();
        var dest = Dest("single.gz");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            _creator.CreateAsync(new ArchiveCreateOptions([dir], dest, ArchiveWriteFormat.Gz)));

        Assert.Contains("只能压缩单个文件", ex.Message);
    }

    [Fact]
    public async Task 单文件格式可压单个文件()
    {
        var file = Source("只有一个.txt");
        File.WriteAllText(file, new string('X', 300));
        var dest = Dest("single.gz");

        var result = await _creator.CreateAsync(
            new ArchiveCreateOptions([file], dest, ArchiveWriteFormat.Gz));

        Assert.True(File.Exists(dest));
        Assert.Equal(1, result.EntryCount);
    }

    [Fact]
    public async Task 输出放在源目录内被拒绝()
    {
        var source = MakeSourceTree();
        // 把压缩包放进要压缩的文件夹里 → 会把自己也压进去
        var bad = Path.Combine(source, "self.zip");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            _creator.CreateAsync(new ArchiveCreateOptions([source], bad)));

        Assert.Contains("不能放在要压缩的文件夹里面", ex.Message);
    }

    [Fact]
    public async Task 空源列表报错()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _creator.CreateAsync(new ArchiveCreateOptions([], Dest("empty.zip"))));
    }

    [Fact]
    public async Task 源不存在报错()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _creator.CreateAsync(new ArchiveCreateOptions(
                [Source("根本不存在")], Dest("missing.zip"))));
    }

    [Fact]
    public async Task 纯空目录默认生成目录条目且排除根目录时不写空包()
    {
        var empty = Source("空目录");
        Directory.CreateDirectory(empty);
        var output = Dest("empty.zip");
        var result = await _creator.CreateAsync(new ArchiveCreateOptions([empty], output));
        Assert.Equal(0, result.EntryCount);
        Assert.Equal(0, result.SourceBytes);
        Assert.True(result.ArchiveBytes > 0);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(output))
        {
            var directory = Assert.Single(zip.Entries);
            Assert.Equal("空目录/", directory.FullName);
            Assert.Equal(0, directory.Length);
        }
        System.IO.Compression.ZipFile.ExtractToDirectory(output, Source("system"));
        Assert.True(Directory.Exists(Source("system/空目录")));
        Assert.Empty(Directory.GetFileSystemEntries(Source("system/空目录")));

        // With the only folder name explicitly excluded there is nothing to store.
        var before = File.ReadAllBytes(output);
        var ex = await Assert.ThrowsAsync<UnZipTool.Core.Exceptions.ArchiveServiceException>(() =>
            _creator.CreateAsync(new ArchiveCreateOptions([empty], output, IncludeRootFolder: false)));
        Assert.Contains("没有可压缩的文件", ex.Message);
        Assert.Equal(before, File.ReadAllBytes(output));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(output)!));
    }

    // ───────────────────────── 失败不留残骸 ─────────────────────────

    [Fact]
    public async Task 中途失败不留下半截的压缩包()
    {
        var dir = MakeSourceTree();
        var dest = Dest("cancel.zip");

        using var cts = new CancellationTokenSource();
        cts.Cancel();   // 立刻取消

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _creator.CreateAsync(new ArchiveCreateOptions([dir], dest), cancellationToken: cts.Token));

        // 目标文件不应存在（临时文件也应被清掉）
        Assert.False(File.Exists(dest), "取消后不应留下目标文件");
        Assert.False(File.Exists(dest + ".part"), "取消后不应留下临时文件");
    }

    // ───────────────────────── 进度与统计 ─────────────────────────

    [Fact]
    public async Task 进度从零涨到一百()
    {
        var dir = MakeSourceTree();
        var reports = new List<double>();
        var progress = new Progress<double>(reports.Add);

        await _creator.CreateAsync(new ArchiveCreateOptions([dir], Dest("progress.zip")), progress);

        // Progress<T> 通过 SynchronizationContext 异步投递回调，
        // 固定延时等它排空是竞态（这个用例一开始就是因此偶发失败的）。
        // 改成轮询等待目标条件，并给一个宽裕的上限。
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !reports.Contains(100))
        {
            await Task.Delay(20);
        }

        Assert.NotEmpty(reports);
        Assert.All(reports, v => Assert.InRange(v, 0, 100));
        Assert.Contains(100, reports);
    }

    [Fact]
    public async Task 进度按字节推进而不是按文件数跳变()
    {
        // 两个体积悬殊的文件：若按文件数上报，会先停在 0% 再直接跳 50%/100%；
        // 按字节上报则应在两者之间出现中间值
        var dir = Source("大小不一");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "小.txt"), new string('x', 100));
        File.WriteAllText(Path.Combine(dir, "大.txt"), new string('y', 2_000_000));

        var reports = new List<double>();
        var progress = new Progress<double>(reports.Add);
        await _creator.CreateAsync(new ArchiveCreateOptions([dir], Dest("sizes.zip")), progress);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !reports.Contains(100))
        {
            await Task.Delay(20);
        }

        // 大文件会把进度推到 0 与 100 之间的若干档位
        Assert.Contains(reports, v => v is > 0 and < 100);
    }

    [Fact]
    public void 工作量预估准确()
    {
        var dir = MakeSourceTree();

        var (count, bytes) = _creator.EstimateWorkload([dir]);

        Assert.Equal(3, count);
        Assert.Equal(500 + 300 + 200, bytes);
    }

    [Fact]
    public async Task 压缩率对有重复内容的数据为正()
    {
        // 全 'A' 的内容高度可压缩
        var dir = MakeSourceTree();
        var dest = Dest("ratio.zip");

        var result = await _creator.CreateAsync(new ArchiveCreateOptions([dir], dest));

        Assert.True(result.SourceBytes > 0);
        Assert.True(result.ArchiveBytes < result.SourceBytes, "重复内容应被压缩变小");
        Assert.True(result.CompressionRatio > 0);
    }

    [Fact]
    public void 压缩率在无原始数据时不为负或除零()
    {
        var result = new ArchiveCreateResult("x.zip", 0, 0, 100);

        Assert.Equal(0, result.CompressionRatio);
    }

    // ───────────────────────── 格式清单一致性 ─────────────────────────

    [Fact]
    public void 每个列出格式都能给出扩展名与显示名()
    {
        foreach (var format in ArchiveWriteFormats.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(ArchiveWriteFormats.Extension(format)));
            Assert.False(string.IsNullOrWhiteSpace(ArchiveWriteFormats.DisplayName(format)));
        }
    }

    [Fact]
    public void 只有gz被标记为单文件格式()
    {
        // 这个判定决定界面是否阻止多选，标错了会让用户压出只含一个文件的包
        foreach (var format in ArchiveWriteFormats.All)
        {
            var expected = format == ArchiveWriteFormat.Gz;
            Assert.Equal(expected, ArchiveWriteFormats.IsSingleFileOnly(format));
        }
    }
}
