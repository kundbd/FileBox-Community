using System;
using System.IO;
using System.Linq;
using System.Text;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// 分卷基础设施的测试（<see cref="SplittingStream"/> 与 <see cref="MultiVolumeStream"/>）。
///
/// 这一层不涉及压缩格式判断，纯粹验证"切"和"接"两件事是否正确 ——
/// 它们是分卷功能的地基，出错的表现是"解压出来少文件或内容错乱"，
/// 属于最难排查的一类问题，所以在这里把边界钉死。
/// </summary>
public sealed class VolumeStreamTests : IDisposable
{
    /// <summary>3 MB 随机数据：不可压缩，保证压缩后仍远大于测试用的卷大小。</summary>
    private static readonly byte[] Payload = BuildPayload();

    private readonly string _directory;

    public VolumeStreamTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "uzt-vol-" + Guid.NewGuid().ToString("N"));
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

    private string P(string name) => Path.Combine(_directory, name);

    // ───────────────────────── 切分 ─────────────────────────

    [Fact]
    public void SplittingStream_CutsIntoFixedSizeVolumes()
    {
        var target = P("out.bin");
        const long volumeSize = 256 * 1024;

        using (var stream = new SplittingStream(target, volumeSize))
        {
            stream.Write(Payload);
            stream.Commit();

            Assert.Equal(VolumeCount(Payload.Length, volumeSize), stream.VolumeCount);
            Assert.Equal(Payload.Length, stream.TotalBytes);
        }

        for (var i = 1; i <= 12; i++)
        {
            var path = target + "." + i.ToString("D3");
            if (!File.Exists(path))
            {
                break;
            }

            var length = new FileInfo(path).Length;

            // 除最后一卷外都必须正好写满
            if (i < 12 && File.Exists(target + "." + (i + 1).ToString("D3")))
            {
                Assert.Equal(volumeSize, length);
            }

            Assert.InRange(length, 1, volumeSize);
        }
    }

    [Fact]
    public void SplittingStream_ReassembledBytesEqualOriginal()
    {
        var target = P("rejoin.bin");

        using (var stream = new SplittingStream(target, 128 * 1024))
        {
            stream.Write(Payload);
            stream.Commit();
        }

        var volumes = MultiVolumeStream.DiscoverVolumes(target + ".001");
        Assert.True(volumes.Count >= 2, "至少要切出 2 卷，否则这条测试没有意义");

        using var joined = new MemoryStream();
        foreach (var volume in volumes)
        {
            using var part = File.OpenRead(volume);
            part.CopyTo(joined);
        }

        Assert.Equal(Payload, joined.ToArray());
    }

    [Fact]
    public void SplittingStream_DoesNotLeaveEmptyTrailingVolume()
    {
        // 正好整卷：不应多出一个 0 字节尾卷
        var target = P("exact.bin");
        const long volumeSize = 64 * 1024;
        var data = new byte[volumeSize * 3];

        using (var stream = new SplittingStream(target, volumeSize))
        {
            stream.Write(data);
            stream.Commit();
        }

        Assert.Equal(3, MultiVolumeStream.DiscoverVolumes(target + ".001").Count);
        Assert.False(File.Exists(target + ".004"));
    }

    [Fact]
    public void SplittingStream_RemovesStaleVolumesFromPreviousRun()
    {
        var target = P("stale.bin");

        // 第一次：5 卷
        using (var stream = new SplittingStream(target, 64 * 1024))
        {
            stream.Write(new byte[64 * 1024 * 5]);
            stream.Commit();
        }

        Assert.Equal(5, MultiVolumeStream.DiscoverVolumes(target + ".001").Count);

        // 第二次：2 卷 —— 旧的 .003/.004/.005 必须消失，
        // 否则拼起来是"正常包 + 一段垃圾"，有些工具仍会打开但数据是错的
        using (var stream = new SplittingStream(target, 64 * 1024))
        {
            stream.Write(new byte[64 * 1024 * 2]);
            stream.Commit();
        }

        Assert.Equal(2, MultiVolumeStream.DiscoverVolumes(target + ".001").Count);
        Assert.False(File.Exists(target + ".003"));
        Assert.False(File.Exists(target + ".004"));
        Assert.False(File.Exists(target + ".005"));
    }

    [Fact]
    public void SplittingStream_WithoutCommit_LeavesNothingBehind()
    {
        var target = P("nocommit.bin");

        using (var stream = new SplittingStream(target, 64 * 1024))
        {
            stream.Write(new byte[200 * 1024]);
            // 故意不 Commit —— 模拟打包中途失败
        }

        Assert.Empty(Directory.GetFiles(_directory, "nocommit.bin*"));
    }

    [Fact]
    public void SplittingStream_Discard_LeavesNothingBehind()
    {
        var target = P("discard.bin");

        using (var stream = new SplittingStream(target, 64 * 1024))
        {
            stream.Write(new byte[200 * 1024]);
            stream.Discard();
        }

        Assert.Empty(Directory.GetFiles(_directory, "discard.bin*"));
    }

    [Fact]
    public void SplittingStream_IsForwardOnly()
    {
        using var stream = new SplittingStream(P("forward.bin"), 64 * 1024);

        Assert.False(stream.CanSeek);
        Assert.False(stream.CanRead);
        Assert.True(stream.CanWrite);
        Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
    }

    [Fact]
    public void SplittingStream_RejectsTooSmallVolumeSize()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SplittingStream(P("tiny.bin"), SplittingStream.MinimumVolumeBytes - 1));
    }

    // ───────────────────────── 关键风险：写入器能否接受不可寻址的输出流 ─────────────────────────

    /// <summary>
    /// SharpCompress 的写入器必须能写进"只进不可寻址"的流。
    ///
    /// 分卷方案完全建立在这个前提上：如果哪个写入器需要 Seek（例如回填头部），
    /// 分卷就得改成"先写临时整包再切"，多占一份与压缩包等大的磁盘空间。
    /// 所以这条测试不只是测行为，更是在守住架构前提。
    /// </summary>
    [Fact]
    public void ZipWriter_WritesToNonSeekableStream()
    {
        var target = P("writer.zip");

        using var splitting = new SplittingStream(target, 256 * 1024);

        using (var writer = WriterFactory.OpenWriter(
                   splitting,
                   ArchiveType.Zip,
                   new ZipWriterOptions(CompressionType.Deflate) { LeaveStreamOpen = true }))
        {
            using var entry = new MemoryStream(Payload);
            writer.Write("data.bin", entry, DateTime.Now);
        }

        splitting.Commit();

        Assert.True(splitting.VolumeCount >= 2, "输出应被切成多卷");

        // 回读：内容必须与原始一致
        using var multi = MultiVolumeStream.Open(target + ".001");
        using var archive = ZipArchive.OpenArchive(multi);
        var file = archive.Entries.Single(e => !e.IsDirectory);

        using var extracted = new MemoryStream();
        using (var source = file.OpenEntryStream())
        {
            source.CopyTo(extracted);
        }

        Assert.Equal(Payload, extracted.ToArray());
    }

    [Fact]
    public void GzipWriter_WritesToNonSeekableStream()
    {
        var target = P("writer.gz");

        using var splitting = new SplittingStream(target, 256 * 1024);

        using (var writer = WriterFactory.OpenWriter(
                   splitting,
                   ArchiveType.GZip,
                   new SharpCompress.Writers.GZip.GZipWriterOptions { LeaveStreamOpen = true }))
        {
            using var entry = new MemoryStream(Payload);
            writer.Write("data.bin", entry, DateTime.Now);
        }

        splitting.Commit();

        Assert.True(splitting.VolumeCount >= 2);

        // gz 是单文件压缩流，拼接后用 GZipStream 解回来比对
        using var multi = MultiVolumeStream.Open(target + ".001");
        using var gunzip = new System.IO.Compression.GZipStream(
            multi, System.IO.Compression.CompressionMode.Decompress);

        using var extracted = new MemoryStream();
        gunzip.CopyTo(extracted);

        Assert.Equal(Payload, extracted.ToArray());
    }

    // ───────────────────────── 拼接读取 ─────────────────────────

    [Fact]
    public void MultiVolumeStream_ReadsAcrossVolumeBoundaries()
    {
        var target = P("cross.bin");

        using (var stream = new SplittingStream(target, 64 * 1024))
        {
            stream.Write(Payload);
            stream.Commit();
        }

        using var multi = MultiVolumeStream.Open(target + ".001");

        Assert.Equal(Payload.Length, multi.Length);
        Assert.Equal(Payload.Length, multi.Seek(0, SeekOrigin.End));

        // 一次读满整个流（内部会跨多次卷边界）
        multi.Seek(0, SeekOrigin.Begin);
        var buffer = new byte[Payload.Length];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = multi.Read(buffer, read, buffer.Length - read);
            if (n <= 0)
            {
                break;
            }

            read += n;
        }

        Assert.Equal(Payload.Length, read);
        Assert.Equal(Payload, buffer);
    }

    [Fact]
    public void MultiVolumeStream_RandomAccessMatchesSource()
    {
        var target = P("random.bin");

        using (var stream = new SplittingStream(target, 64 * 1024))
        {
            stream.Write(Payload);
            stream.Commit();
        }

        using var multi = MultiVolumeStream.Open(target + ".001");

        var random = new Random(7);
        for (var i = 0; i < 40; i++)
        {
            var offset = random.Next(Payload.Length);
            var length = Math.Min(random.Next(1, 4096), Payload.Length - offset);

            multi.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[length];
            var read = 0;
            while (read < length)
            {
                var n = multi.Read(buffer, read, length - read);
                if (n <= 0)
                {
                    break;
                }

                read += n;
            }

            Assert.Equal(Payload.AsSpan(offset, length).ToArray(), buffer);
        }
    }

    [Fact]
    public void MultiVolumeStream_MissingMiddleVolume_ThrowsClearError()
    {
        var target = P("gap.bin");

        using (var stream = new SplittingStream(target, 64 * 1024))
        {
            stream.Write(Payload);
            stream.Commit();
        }

        Assert.True(File.Exists(target + ".003"));
        File.Delete(target + ".003");

        var ex = Assert.Throws<ArchiveServiceException>(() => MultiVolumeStream.Open(target + ".001"));
        Assert.Contains("分卷不完整", ex.Message, StringComparison.Ordinal);
        Assert.Contains(".003", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MultiVolumeStream_MissingFirstVolume_ThrowsClearError()
    {
        var ex = Assert.Throws<ArchiveServiceException>(
            () => MultiVolumeStream.Open(P("nothing.zip.001")));

        Assert.Contains("找不到分卷的第一卷", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MultiVolumeStream_RecognisesVolumeNames()
    {
        Assert.True(MultiVolumeStream.IsFirstVolume("x.zip.001"));
        Assert.True(MultiVolumeStream.IsFirstVolume(@"C:\a\b\备份.tar.gz.001"));
        Assert.False(MultiVolumeStream.IsFirstVolume("x.zip.002"));
        Assert.False(MultiVolumeStream.IsFirstVolume("x.zip"));

        Assert.True(MultiVolumeStream.IsVolumePart("x.zip.002"));
        Assert.True(MultiVolumeStream.IsVolumePart("x.7z.1234"));
        Assert.False(MultiVolumeStream.IsVolumePart("x.zip"));
        Assert.False(MultiVolumeStream.IsVolumePart("v1.2.zip"));
    }

    /// <summary>期望的卷数：向上取整。</summary>
    private static int VolumeCount(long total, long volumeSize)
        => (int)((total + volumeSize - 1) / volumeSize);

    private static byte[] BuildPayload()
    {
        var data = new byte[3 * 1024 * 1024];
        new Random(20260924).NextBytes(data);

        // 掺一段可压缩内容，避免整包都是随机数据（更贴近真实场景）
        var text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("UnZipTool 分卷压缩测试\n", 4000)));
        Array.Copy(text, data, Math.Min(text.Length, data.Length));

        return data;
    }
}
