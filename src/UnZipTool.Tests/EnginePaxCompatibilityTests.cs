using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class EnginePaxCompatibilityTests : IDisposable
{
    private static readonly string LongKey =
        string.Join('/', Enumerable.Repeat("中文" + new string('x', 58), 5)) + "/内容.txt";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-pax-tests-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaxLongNameZeroOneByteTail_AllSelectedSinglePreserveContent(bool gzip)
    {
        Directory.CreateDirectory(_root);
        var longPayload = Random(4096, 1);
        byte[] one = [0xA5];
        var tailPayload = Random(8192, 2);
        var archive = CreatePaxArchive("pax-long", gzip, [
            (LongKey, longPayload),
            ("zero.bin", []),
            ("one.bin", one),
            ("tail.bin", tailPayload)]);

        var engine = new ArchiveService();
        var listed = engine.OpenArchive(archive);
        Assert.Equal(4, listed.Count);
        Assert.Equal([LongKey, "zero.bin", "one.bin", "tail.bin"], listed.Select(static e => e.FileName).ToArray());
        Assert.DoesNotContain(listed, static e => e.FileName.Contains("PaxHeader", StringComparison.OrdinalIgnoreCase));

        var all = Path.Combine(_root, "all-" + gzip);
        await engine.ExtractToDirectoryAsync(archive, all);
        Assert.Equal(4, Directory.GetFiles(all, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(SHA256.HashData(longPayload), SHA256.HashData(File.ReadAllBytes(Path.Combine(all, LongKey))));
        Assert.Empty(File.ReadAllBytes(Path.Combine(all, "zero.bin")));
        Assert.Equal(one, File.ReadAllBytes(Path.Combine(all, "one.bin")));
        Assert.Equal(SHA256.HashData(tailPayload), SHA256.HashData(File.ReadAllBytes(Path.Combine(all, "tail.bin"))));

        var selected = Path.Combine(_root, "selected-" + gzip);
        await engine.ExtractEntriesAsync(archive, selected, [LongKey, "tail.bin"]);
        Assert.Equal(2, Directory.GetFiles(selected, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(SHA256.HashData(longPayload), SHA256.HashData(File.ReadAllBytes(Path.Combine(selected, LongKey))));
        Assert.Equal(SHA256.HashData(tailPayload), SHA256.HashData(File.ReadAllBytes(Path.Combine(selected, "tail.bin"))));

        var previewTail = Path.Combine(_root, "preview-tail-" + gzip + ".bin");
        await engine.ExtractEntryAsync(archive, "tail.bin", previewTail);
        Assert.Equal(SHA256.HashData(tailPayload), SHA256.HashData(File.ReadAllBytes(previewTail)));

        var previewLong = Path.Combine(_root, "preview-long-" + gzip + ".bin");
        await engine.ExtractEntryAsync(archive, LongKey, previewLong);
        Assert.Equal(SHA256.HashData(longPayload), SHA256.HashData(File.ReadAllBytes(previewLong)));
    }

    [Theory]
    [InlineData(false, "../escape.txt", "file")]
    [InlineData(true, "../escape.txt", "file")]
    [InlineData(false, "C:/escape.txt", "file")]
    [InlineData(true, "C:/escape.txt", "file")]
    [InlineData(false, "safe-name", "symlink")]
    [InlineData(true, "safe-name", "symlink")]
    [InlineData(false, "safe-name", "hardlink")]
    [InlineData(true, "safe-name", "hardlink")]
    public async Task PaxUnsafeTrailingEntry_RejectsWholeArchiveBeforeWriting(bool gzip, string unsafeName, string kind)
    {
        Directory.CreateDirectory(_root);
        var sentinelPath = Path.Combine(_root, "outside-sentinel.txt");
        var sentinel = Encoding.UTF8.GetBytes("sentinel-do-not-touch");
        File.WriteAllBytes(sentinelPath, sentinel);

        var archive = CreateUnsafeArchive(gzip, unsafeName, kind);
        var destination = Path.Combine(_root, "unsafe-out-" + gzip + "-" + kind);

        await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            new ArchiveService().ExtractToDirectoryAsync(archive, destination));

        Assert.Equal(SHA256.HashData(sentinel), SHA256.HashData(File.ReadAllBytes(sentinelPath)));
        Assert.False(File.Exists(Path.Combine(_root, "escape.txt")));
        AssertNoFiles(destination);
    }

    [Theory]
    [InlineData(false, "length")]
    [InlineData(true, "length")]
    [InlineData(false, "truncate")]
    [InlineData(true, "truncate")]
    public async Task PaxDamagedMetadata_FailsClosedWithoutPending(bool gzip, string damage)
    {
        Directory.CreateDirectory(_root);
        var tar = BuildPaxTar([(LongKey, Random(2048, 3)), ("tail.bin", Random(64, 4))]);
        tar = damage == "length" ? CorruptFirstPaxRecordLength(tar) : TruncateFirstPaxRecord(tar);
        var archive = WriteFixture("pax-damaged-" + damage, tar, gzip);
        var destination = Path.Combine(_root, "damaged-out-" + damage + "-" + gzip);

        var engine = new ArchiveService();
        Assert.Throws<CorruptedArchiveException>(() => engine.OpenArchive(archive));
        await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            engine.ExtractToDirectoryAsync(archive, destination));

        AssertNoFiles(destination);
    }

    [Fact]
    public async Task RawV7GbkName_StaysOnLegacyRouteAndExtracts()
    {
        Directory.CreateDirectory(_root);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936);
        var name = new string('中', 30) + "名字.txt";
        var payload = Random(333, 7);

        var tar = BuildV7Tar("placeholder.bin", payload);
        PatchV7Name(tar, gbk.GetBytes(name));
        var archive = WriteFixture("v7-gbk", tar, gzip: false);

        var engine = new ArchiveService();
        Assert.Equal(name, Assert.Single(engine.OpenArchive(archive)).FileName);

        var destination = Path.Combine(_root, "v7-out");
        await engine.ExtractToDirectoryAsync(archive, destination);
        var file = Assert.Single(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
        Assert.Equal(name, Path.GetFileName(file));
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(File.ReadAllBytes(file)));

        var preview = Path.Combine(_root, "v7-preview.bin");
        await engine.ExtractEntryAsync(archive, name, preview);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(File.ReadAllBytes(preview)));
    }

    private static byte[] Random(int size, int seed)
    {
        var bytes = new byte[size];
        new System.Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static byte[] BuildPaxTar((string Name, byte[] Data)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var writer = new TarWriter(buffer, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(data, writable: false)
                });
        }
        return buffer.ToArray();
    }

    private static byte[] BuildV7Tar(string name, byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var writer = new TarWriter(buffer, TarEntryFormat.V7, leaveOpen: true))
            writer.WriteEntry(new V7TarEntry(TarEntryType.V7RegularFile, name)
            {
                DataStream = new MemoryStream(data, writable: false)
            });
        return buffer.ToArray();
    }

    private static byte[] CorruptFirstPaxRecordLength(byte[] tar)
    {
        var copy = (byte[])tar.Clone();
        var start = 512;
        var end = start;
        while (end < copy.Length && copy[end] != (byte)' ') end++;
        var width = end - start;
        Encoding.ASCII.GetBytes(new string('9', width), 0, width, copy, start);
        return copy;
    }

    private static byte[] TruncateFirstPaxRecord(byte[] tar)
    {
        var copy = new byte[512 + 16];
        Array.Copy(tar, copy, copy.Length);
        return copy;
    }

    private static void PatchV7Name(byte[] tar, byte[] nameBytes)
    {
        Assert.True(nameBytes.Length <= 100, "GBK name must fit the V7 name field.");
        Array.Clear(tar, 0, 100);
        Array.Copy(nameBytes, tar, nameBytes.Length);

        for (var i = 148; i < 156; i++) tar[i] = 0x20;
        uint sum = 0;
        for (var i = 0; i < 512; i++) sum += tar[i];
        Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0'), tar.AsSpan(148, 6));
        tar[154] = 0;
        tar[155] = 0x20;
    }

    private string CreatePaxArchive(string label, bool gzip, (string Name, byte[] Data)[] entries)
        => WriteFixture(label, BuildPaxTar(entries), gzip);

    private string CreateUnsafeArchive(bool gzip, string unsafeName, string kind)
    {
        using var buffer = new MemoryStream();
        using (var writer = new TarWriter(buffer, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "benign.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("benign"), writable: false)
            });
            TarEntry trailing = kind switch
            {
                "symlink" => new PaxTarEntry(TarEntryType.SymbolicLink, unsafeName) { LinkName = "../outside-sentinel.txt" },
                "hardlink" => new PaxTarEntry(TarEntryType.HardLink, unsafeName) { LinkName = "../outside-sentinel.txt" },
                _ => new PaxTarEntry(TarEntryType.RegularFile, unsafeName)
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes("malicious"), writable: false)
                }
            };
            writer.WriteEntry(trailing);
        }
        return WriteFixture("pax-unsafe-" + (gzip ? "gz-" : "raw-") + kind, buffer.ToArray(), gzip);
    }

    private string WriteFixture(string label, byte[] tar, bool gzip)
    {
        var path = Path.Combine(_root, label + (gzip ? ".tar.gz" : ".tar"));
        if (!gzip)
        {
            File.WriteAllBytes(path, tar);
            return path;
        }

        using var file = File.Create(path);
        using var compressed = new GZipStream(file, CompressionLevel.Fastest);
        compressed.Write(tar);
        return path;
    }

    private static void AssertNoFiles(string destination)
    {
        if (Directory.Exists(destination))
            Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
    }

    public void Dispose()
    {
        var tempPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        var fullRoot = Path.GetFullPath(_root);
        if (!fullRoot.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid test cleanup root.");
        if (Directory.Exists(fullRoot)) Directory.Delete(fullRoot, recursive: true);
    }
}
