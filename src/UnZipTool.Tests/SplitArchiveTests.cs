using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Formats;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// 分卷压缩的端到端测试：**用我们自己的创建服务切卷，再用我们自己的解压服务打开**。
///
/// 之所以必须走这一层而不是只测底层流：分卷最容易出的问题是
/// "切出来了、自己却打不开" —— 底层流各自都对，但没接到服务的打开路径上。
/// 这类问题在单元测试里看不出来，只有端到端跑一遍才暴露。
/// </summary>
public sealed class SplitArchiveTests : IDisposable
{
    /// <summary>测试卷大小。远小于数据类型的最小档位（10 MB），让切分快速可测。</summary>
    private const long VolumeSize = 256 * 1024;

    /// <summary>每个源文件 400 KB 随机数据 —— 不可压缩，保证压缩后仍会切成多卷。</summary>
    private const int FileSize = 400 * 1024;

    private readonly string _directory;
    private readonly ArchiveCreateService _creator = new();
    private readonly ArchiveService _reader = new();

    public SplitArchiveTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "uzt-split-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ───────────────────────── 端到端：切了要能自己打开 ─────────────────────────

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip, ".zip")]
    [InlineData(ArchiveWriteFormat.TarGz, ".tar.gz")]
    [InlineData(ArchiveWriteFormat.TarBz2, ".tar.bz2")]
    [InlineData(ArchiveWriteFormat.Tar, ".tar")]
    public async Task SplitArchive_RoundTripsThroughOwnServices(ArchiveWriteFormat format, string extension)
    {
        var sources = CreateSourceFiles();
        var target = Path.Combine(_directory, "pack" + extension);

        var result = await _creator.CreateAsync(new ArchiveCreateOptions(
            sources,
            target,
            format,
            VolumeSizeBytes: VolumeSize));

        Assert.True(result.IsSplit);
        Assert.True(result.VolumeCount >= 2, $"{extension} 应被切成多卷，实际 {result.VolumeCount} 卷");

        var firstVolume = target + ".001";
        Assert.True(File.Exists(firstVolume));

        // ① 列表：条目数必须与源一致
        var entries = _reader.OpenArchive(firstVolume);
        Assert.Equal(sources.Count, entries.Count);

        // ② 解压：内容必须逐字节一致
        var output = Path.Combine(_directory, "out-" + format);
        await _reader.ExtractToDirectoryAsync(firstVolume, output);

        foreach (var source in sources)
        {
            var extracted = Path.Combine(output, Path.GetFileName(source));
            Assert.True(File.Exists(extracted), $"缺少 {Path.GetFileName(source)}");
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(extracted));
        }
    }

    [Fact]
    public async Task SplitArchive_GzVolume_RoundTrips()
    {
        // gz 是单文件压缩流，单独测一遍
        var source = Path.Combine(_directory, "single.bin");
        File.WriteAllBytes(source, RandomBytes(FileSize));

        var target = Path.Combine(_directory, "single.gz");
        var result = await _creator.CreateAsync(new ArchiveCreateOptions(
            [source],
            target,
            ArchiveWriteFormat.Gz,
            VolumeSizeBytes: VolumeSize));

        Assert.True(result.VolumeCount >= 2);

        // 拼接后交给 GZipStream 解回来比对
        using var joined = new MemoryStream();
        foreach (var volume in Directory.GetFiles(_directory, "single.gz.*").OrderBy(p => p))
        {
            using var part = File.OpenRead(volume);
            part.CopyTo(joined);
        }

        joined.Position = 0;
        using var gunzip = new System.IO.Compression.GZipStream(
            joined, System.IO.Compression.CompressionMode.Decompress);
        using var extracted = new MemoryStream();
        gunzip.CopyTo(extracted);

        Assert.Equal(File.ReadAllBytes(source), extracted.ToArray());
    }

    // ───────────────────────── 卷大小与数量 ─────────────────────────

    [Fact]
    public async Task SplitArchive_EveryVolumeExceptLastIsExactlyFull()
    {
        var sources = CreateSourceFiles();
        var target = Path.Combine(_directory, "sized.zip");

        var result = await _creator.CreateAsync(new ArchiveCreateOptions(
            sources,
            target,
            ArchiveWriteFormat.Zip,
            VolumeSizeBytes: VolumeSize));

        var volumes = result.VolumePaths!;
        Assert.True(volumes.Count >= 2);

        for (var i = 0; i < volumes.Count; i++)
        {
            var length = new FileInfo(volumes[i]).Length;

            if (i < volumes.Count - 1)
            {
                Assert.Equal(VolumeSize, length);
            }
            else
            {
                Assert.InRange(length, 1, VolumeSize);
            }
        }

        // 卷号连续且从 001 开始
        for (var i = 0; i < volumes.Count; i++)
        {
            Assert.Equal(target + "." + (i + 1).ToString("D3"), volumes[i]);
        }
    }

    [Fact]
    public async Task SplitArchive_ContentMatchesUnsplitArchive()
    {
        // 同一批源分别做成"分卷"和"不分卷"，**解出来的内容**必须一致。
        //
        // 注意比的是内容而不是压缩包字节数：分卷输出流是"只进不可寻址"的，
        // ZIP 写入器因此无法回填本地文件头，只能改用**数据描述符**
        // （ZIP 规范里的 flag bit 3，把 CRC 与长度写到数据之后），
        // 每个条目大约多 16 字节。这是完全合规的 ZIP，所有工具都能读，
        // 但两种产物的字节数不相等 —— 所以不能拿字节数做断言。
        var sources = CreateSourceFiles();

        var plain = Path.Combine(_directory, "plain.zip");
        await _creator.CreateAsync(new ArchiveCreateOptions(sources, plain, ArchiveWriteFormat.Zip));

        var split = Path.Combine(_directory, "split.zip");
        var result = await _creator.CreateAsync(new ArchiveCreateOptions(
            sources, split, ArchiveWriteFormat.Zip, VolumeSizeBytes: VolumeSize));

        Assert.True(result.VolumeCount >= 2);

        var plainOut = Path.Combine(_directory, "out-plain");
        var splitOut = Path.Combine(_directory, "out-split");

        await _reader.ExtractToDirectoryAsync(plain, plainOut);
        await _reader.ExtractToDirectoryAsync(result.VolumePaths![0], splitOut);

        foreach (var source in sources)
        {
            var name = Path.GetFileName(source);
            Assert.Equal(
                File.ReadAllBytes(Path.Combine(plainOut, name)),
                File.ReadAllBytes(Path.Combine(splitOut, name)));
        }
    }

    // ───────────────────────── 打开方式 ─────────────────────────

    [Fact]
    public async Task SplitArchive_CanBeOpenedFromAnyVolume()
    {
        var sources = CreateSourceFiles();
        var target = Path.Combine(_directory, "anyvol.zip");

        await _creator.CreateAsync(new ArchiveCreateOptions(
            sources, target, ArchiveWriteFormat.Zip, VolumeSizeBytes: VolumeSize));

        // 从第一卷、中间卷分别打开，结果应当一致
        var fromFirst = _reader.OpenArchive(target + ".001");
        var fromThird = _reader.OpenArchive(target + ".003");

        Assert.Equal(fromFirst.Count, fromThird.Count);
        Assert.Equal(
            fromFirst.Select(e => e.FileName).OrderBy(n => n),
            fromThird.Select(e => e.FileName).OrderBy(n => n));
    }

    [Fact]
    public async Task SplitArchive_MissingVolume_GivesClearError()
    {
        var sources = CreateSourceFiles();
        var target = Path.Combine(_directory, "broken.zip");

        await _creator.CreateAsync(new ArchiveCreateOptions(
            sources, target, ArchiveWriteFormat.Zip, VolumeSizeBytes: VolumeSize));

        Assert.True(File.Exists(target + ".002"));
        File.Delete(target + ".002");

        var ex = Assert.Throws<ArchiveServiceException>(() => _reader.OpenArchive(target + ".001"));
        Assert.Contains("分卷不完整", ex.Message, StringComparison.Ordinal);
        Assert.Contains(".002", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 默认解压目录名必须由"基名"推出。
    ///
    /// 直接用 <c>Path.GetFileNameWithoutExtension("备份.zip.001")</c> 会得到
    /// <c>备份.zip</c>，于是目录叫「备份.zip_解压后」—— 用户从没起过这个名字。
    /// 这条规则被 6 处调用点共用（右键解压、批量解压、解压到桌面、界面默认目标目录…），
    /// 所以钉在 helper 上。
    /// </summary>
    [Theory]
    [InlineData("备份.zip", "备份")]
    [InlineData("备份.zip.001", "备份")]
    [InlineData("备份.zip.007", "备份")]
    [InlineData("备份.7z.001", "备份")]
    [InlineData("备份.tar.001", "备份")]
    [InlineData(@"D:\下载\备份.tar.gz.001", "备份.tar")]
    [InlineData(@"D:\下载\普通文件.zip", "普通文件")]
    public void ArchiveBaseName_StripsVolumeSuffixThenExtension(string path, string expected)
        => Assert.Equal(expected, ArchiveInput.GetArchiveBaseName(path));

    [Fact]
    public void VolumeExtension_ResolvesUnderlyingFormat()
    {
        // .001 本身不表达格式，探测器必须剥掉卷号按主干判断
        Assert.Equal(ArchiveFormat.Zip, ArchiveFormatDetector.DetectByExtension("x.zip.001"));
        Assert.Equal(ArchiveFormat.SevenZip, ArchiveFormatDetector.DetectByExtension("x.7z.001"));
        Assert.Equal(ArchiveFormat.Tar, ArchiveFormatDetector.DetectByExtension("x.tar.001"));
        Assert.Equal(ArchiveFormat.GZip, ArchiveFormatDetector.DetectByExtension("x.tar.gz.001"));
        Assert.Equal(ArchiveFormat.BZip2, ArchiveFormatDetector.DetectByExtension("x.tar.bz2.002"));
        Assert.Equal(ArchiveFormat.Unknown, ArchiveFormatDetector.DetectByExtension("x.txt.001"));

        Assert.True(ArchiveFormatDetector.IsSupportedExtension("备份.zip.001"));
    }

    // ───────────────────────── 回归：不影响不分卷 ─────────────────────────

    [Fact]
    public async Task Unsplit_StillProducesSingleFile()
    {
        var sources = CreateSourceFiles();
        var target = Path.Combine(_directory, "normal.zip");

        var result = await _creator.CreateAsync(new ArchiveCreateOptions(sources, target));

        Assert.False(result.IsSplit);
        Assert.Equal(1, result.VolumeCount);
        Assert.True(File.Exists(target));
        Assert.False(File.Exists(target + ".001"));

        // 结果文案不该出现"卷"字
        Assert.DoesNotContain("卷", result.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Split_ResultDescribesVolumeCount()
    {
        var sources = CreateSourceFiles();
        var target = Path.Combine(_directory, "desc.zip");

        var result = await _creator.CreateAsync(new ArchiveCreateOptions(
            sources, target, ArchiveWriteFormat.Zip, VolumeSizeBytes: VolumeSize));

        Assert.Contains("卷", result.Describe(), StringComparison.Ordinal);

        // 体积统计必须是各卷之和，否则会算出"省 97%"这种荒唐压缩率
        var sum = result.VolumePaths!.Sum(p => new FileInfo(p).Length);
        Assert.Equal(sum, result.ArchiveBytes);
    }

    [Fact]
    public async Task Split_RerunWithFewerVolumes_LeavesNoStaleParts()
    {
        var target = Path.Combine(_directory, "rerun.zip");
        var big = Path.Combine(_directory, "big.bin");
        File.WriteAllBytes(big, RandomBytes(FileSize * 3));

        var first = await _creator.CreateAsync(new ArchiveCreateOptions(
            [big], target, ArchiveWriteFormat.Zip, VolumeSizeBytes: VolumeSize));

        Assert.True(first.VolumeCount >= 3);

        var small = Path.Combine(_directory, "small.bin");
        File.WriteAllBytes(small, RandomBytes(FileSize / 4));

        var second = await _creator.CreateAsync(new ArchiveCreateOptions(
            [small], target, ArchiveWriteFormat.Zip, VolumeSizeBytes: VolumeSize));

        Assert.True(second.VolumeCount < first.VolumeCount);

        // 上一次的多余卷必须被清掉：留着会让拼接结果变成"好包 + 一段垃圾"
        var leftovers = Directory.GetFiles(_directory, "rerun.zip.*")
            .Where(p => !second.VolumePaths!.Contains(p))
            .ToList();

        Assert.Empty(leftovers);
    }

    // ───────────────────────── 辅助 ─────────────────────────

    private List<string> CreateSourceFiles()
    {
        var folder = Path.Combine(_directory, "src-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(folder);

        var files = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var path = Path.Combine(folder, $"data{i}.bin");
            File.WriteAllBytes(path, RandomBytes(FileSize));
            files.Add(path);
        }

        return files;
    }

    private static byte[] RandomBytes(int count)
    {
        var buffer = new byte[count];
        new Random(count).NextBytes(buffer);
        return buffer;
    }
}
