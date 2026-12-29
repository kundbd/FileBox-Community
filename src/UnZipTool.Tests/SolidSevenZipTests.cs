using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 固实 7z 的多个文件可以共享一条压缩流。逐条重新开始解码会重复处理前面的数据，
/// 应使用 <c>archive.ExtractAllEntries()</c> 顺序读取。
/// <c>IArchive.IsSolid</c> 可能不准确，另用条目标记核对测试样本。
/// 两个包内容相同，分别使用固实和非固实模式，测试不要求安装 7-Zip。
/// </summary>
public sealed class SolidSevenZipTests : IDisposable
{
    private readonly string _root;
    private readonly ArchiveService _service = new();

    public SolidSevenZipTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-solid-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>固实 7z（Solid=+，Blocks=1，40 个文件，解压后约 17 MB）。</summary>
    private static string SolidArchive =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "solid-7z.7z");

    /// <summary>同内容的非固实 7z（Solid=-，Blocks=40），用作对照。</summary>
    private static string PlainArchive =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "plain-7z.7z");

    private static (int Files, long Bytes) Stat(string dir)
    {
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
        return (files.Length, files.Sum(f => new FileInfo(f).Length));
    }

    [Fact]
    public async Task 固实7z能正确解出全部文件()
    {
        var solidDest = Path.Combine(_root, "solid-correct");
        var plainDest = Path.Combine(_root, "plain-correct");

        await _service.ExtractToDirectoryAsync(SolidArchive, solidDest);
        await _service.ExtractToDirectoryAsync(PlainArchive, plainDest);

        var (solidFiles, solidBytes) = Stat(solidDest);
        var (plainFiles, plainBytes) = Stat(plainDest);

        // 两个包内容相同，只是固实方式不同 —— 解出来必须完全一样
        Assert.Equal(40, solidFiles);
        Assert.Equal(40, plainFiles);
        Assert.Equal(plainBytes, solidBytes);
    }

    [Fact]
    public async Task 固实7z的文件内容与非固实版逐字节一致()
    {
        var solidDest = Path.Combine(_root, "solid-hash");
        var plainDest = Path.Combine(_root, "plain-hash");

        await _service.ExtractToDirectoryAsync(SolidArchive, solidDest);
        await _service.ExtractToDirectoryAsync(PlainArchive, plainDest);

        // 逐个文件比对内容 —— 顺序读走错了会解出错误的数据，
        // 只数文件数和字节数是发现不了的
        foreach (var plainFile in Directory.GetFiles(plainDest, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(plainFile);
            var solidFile = Directory.GetFiles(solidDest, name, SearchOption.AllDirectories).SingleOrDefault();

            Assert.NotNull(solidFile);
            Assert.Equal(await File.ReadAllBytesAsync(plainFile), await File.ReadAllBytesAsync(solidFile!));
        }
    }

    [Fact]
    public async Task 选择性解压全部条目时结果与整包解压一致()
    {
        // 「全选 → 仅解压选中」在 Core 里会被识别成整包解压并走顺序读
        // （否则对固实包就是 O(N²)，见 ArchiveService.ExtractEntriesCore）。
        // 这条确认那条分支解出来的东西和整包解压**完全一致** ——
        // 走捷径但不能解错。
        var fullDest = Path.Combine(_root, "full");
        var selectedDest = Path.Combine(_root, "selected");

        await _service.ExtractToDirectoryAsync(SolidArchive, fullDest);

        var keys = await Task.Run(() => _service.OpenArchive(SolidArchive)
            .Select(e => e.FileName)
            .ToArray());

        await _service.ExtractEntriesAsync(SolidArchive, selectedDest, keys);

        var (fullFiles, fullBytes) = Stat(fullDest);
        var (selectedFiles, selectedBytes) = Stat(selectedDest);

        Assert.Equal(fullFiles, selectedFiles);
        Assert.Equal(fullBytes, selectedBytes);
    }

    [Theory]
    [InlineData("solid-7z.7z", false)]
    [InlineData("plain-7z.7z", false)]
    [InlineData("solid-7z.7z", true)]
    public async Task PartialSelectionMatchesFullExtraction(string fixture, bool lastOnly)
    {
        var archive = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture);
        var entries = _service.OpenArchive(archive);
        var keys = (lastOnly ? entries.TakeLast(1) : entries.Where((_, i) => i % 2 == 1))
            .Select(e => e.FileName).ToArray();
        var full = Path.Combine(_root, "reference");
        var selected = Path.Combine(_root, "partial");
        await _service.ExtractToDirectoryAsync(archive, full);
        var values = new List<double>();

        // 重复选择和已消失的条目不能影响输出与进度。
        await _service.ExtractEntriesAsync(archive, selected,
            keys.Concat([keys[0], "missing.txt"]).ToArray(), new InlineProgress(values.Add));

        var actual = Directory.GetFiles(selected, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(selected, p)).OrderBy(p => p).ToArray();
        Assert.Equal(keys.Select(k => k.Replace('/', Path.DirectorySeparatorChar)).OrderBy(k => k), actual);
        foreach (var relative in actual)
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(full, relative)),
                await File.ReadAllBytesAsync(Path.Combine(selected, relative)));
        Assert.Equal(0, values[0]);
        Assert.Equal(100, values[^1]);
        Assert.All(values, value => Assert.InRange(value, 0, 100));
        Assert.Equal(values.OrderBy(v => v), values);
    }

    [Fact]
    public async Task PartialSelectionStopsAfterCancellation()
    {
        var keys = _service.OpenArchive(SolidArchive).Where((_, i) => i % 2 == 1)
            .Select(e => e.FileName).ToArray();
        var output = Path.Combine(_root, "cancelled");
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(value => { if (value > 0) cancellation.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _service.ExtractEntriesAsync(SolidArchive, output, keys, progress, cancellation.Token));

        Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public void EntrySolidFlagsDistinguishTheFixtures()
    {
        // 锁定分流所依赖的库行为，不能改用结果不可靠的 archive.IsSolid。
        using var solid = SharpCompress.Archives.ArchiveFactory.OpenArchive(SolidArchive);
        using var plain = SharpCompress.Archives.ArchiveFactory.OpenArchive(PlainArchive);
        Assert.Contains(solid.Entries, entry => entry.IsSolid);
        Assert.DoesNotContain(plain.Entries, entry => entry.IsSolid);
    }
}
