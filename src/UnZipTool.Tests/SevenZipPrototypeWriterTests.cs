using System.Text;
using ICSharpCode.SharpZipLib.Checksum;
using SharpCompress.Archives;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 自研 7z 写入原型（<see cref="SevenZipPrototypeWriter"/>）的独立验证。
///
/// 覆盖四类：**往返正确性**（中文名、多文件、目录、空文件、较大可压文件）、
/// **零条目/纯空流归档**、**结构与字节布局**（签名头、CRC、LZMA coder 描述、MTime）、
/// **拒绝规则与取消清理**（坏路径、重解析点、危险归档名、重名/父子冲突、已有目标、
/// 预取消、进度触发取消）。
///
/// 读取一律走 SharpCompress，与生产代码（ArchiveCheckService / ArchiveService）同一条路径。
/// </summary>
public sealed class SevenZipPrototypeWriterTests : IDisposable
{
    private readonly string _root;
    private readonly SevenZipPrototypeWriter _writer = new();

    public SevenZipPrototypeWriterTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-7z-proto-" + Guid.NewGuid().ToString("N")[..8]);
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
            // 临时目录清理失败不影响测试结论。
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 夹具辅助
    // ─────────────────────────────────────────────────────────────

    private string InRoot(string relative) => Path.Combine(_root, relative);

    private string WriteSourceFile(string relative, byte[] content)
    {
        var path = InRoot(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private string WriteSourceText(string relative, string content)
        => WriteSourceFile(relative, Encoding.UTF8.GetBytes(content));

    private static SevenZipPrototypeEntry FileEntry(string source, string name)
        => new(source, name);

    private static SevenZipPrototypeEntry DirEntry(string source, string name)
        => new(source, name, IsDirectory: true);

    /// <summary>用 SharpCompress 完整读出：文件名 → 内容，外加目录名单。</summary>
    private static Dictionary<string, byte[]> ReadArchive(string path, out List<string> directories)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        directories = [];

        using var archive = ArchiveFactory.OpenArchive(path);
        foreach (var entry in archive.Entries)
        {
            var key = (entry.Key ?? string.Empty).TrimEnd('/');
            if (entry.IsDirectory)
            {
                directories.Add(key);
                continue;
            }

            using var stream = entry.OpenEntryStream();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            files[key] = buffer.ToArray();
        }

        return files;
    }

    private static uint Crc32Of(byte[] data)
    {
        var crc = new Crc32();
        crc.Update(new ArraySegment<byte>(data));
        return (uint)crc.Value;
    }

    private static ulong ReadUInt64LE(byte[] data, int offset)
    {
        ulong value = 0;
        for (var i = 0; i < 8; i++)
        {
            value |= (ulong)data[offset + i] << (8 * i);
        }

        return value;
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i + needle.Length <= haystack.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return i;
            }
        }

        return -1;
    }

    // ─────────────────────────────────────────────────────────────
    // 1. 往返正确性
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task 中文多文件目录空文件能完整往返()
    {
        var doc = WriteSourceText("src/中文文件名.txt", "第一行\n第二行：中文内容\n");
        var nested = WriteSourceText("src/子目录/二.txt", new string('文', 5000));
        var empty = WriteSourceFile("src/空文件.txt", []);
        var rootDir = Directory.CreateDirectory(InRoot("src")).FullName;
        var subDir = Directory.CreateDirectory(InRoot("src/子目录")).FullName;

        var destination = InRoot("out/中文归档.7z");
        var entries = new List<SevenZipPrototypeEntry>
        {
            DirEntry(rootDir, "资料"),
            FileEntry(doc, "资料/中文文件名.txt"),
            DirEntry(subDir, "资料/子目录"),
            FileEntry(nested, "资料/子目录/二.txt"),
            FileEntry(empty, "资料/空文件.txt"),
        };

        var progress = new List<double>();
        await _writer.CreateAsync(entries, destination, new InlineProgress(progress.Add));

        Assert.True(File.Exists(destination));

        var files = ReadArchive(destination, out var directories);

        // 目录顺序 = 条目顺序；名字是原样的 UTF-16
        Assert.Equal(new[] { "资料", "资料/子目录" }, directories);
        Assert.Equal(3, files.Count);
        Assert.Equal(File.ReadAllBytes(doc), files["资料/中文文件名.txt"]);
        Assert.Equal(File.ReadAllBytes(nested), files["资料/子目录/二.txt"]);
        Assert.Empty(files["资料/空文件.txt"]);

        // 进度：按输入字节、从 0 到 100、单调不减
        Assert.Equal(0, progress[0]);
        Assert.Equal(100, progress[^1]);
        Assert.Equal(progress.OrderBy(v => v), progress);
        Assert.All(progress, value => Assert.InRange(value, 0, 100));
    }

    [Fact]
    public async Task 多文件逐个独立非固实且内容互不影响()
    {
        var sources = new List<(string Source, string Name, byte[] Content)>();
        for (var i = 0; i < 12; i++)
        {
            // 每个文件内容不同，防止“共用一条流”时互相串数据还能碰巧通过
            var content = Encoding.UTF8.GetBytes($"文件 {i}：" + new string((char)('a' + i), 1000 + (i * 37)));
            var relative = $"many/f{i:D2}.txt";
            sources.Add((WriteSourceFile(relative, content), relative, content));
        }

        var destination = InRoot("many.7z");
        await _writer.CreateAsync(
            sources.Select(s => FileEntry(s.Source, s.Name)).ToList(),
            destination);

        var files = ReadArchive(destination, out var directories);
        Assert.Empty(directories);
        Assert.Equal(sources.Count, files.Count);
        foreach (var (_, name, content) in sources)
        {
            Assert.Equal(content, files[name]);
        }
    }

    [Fact]
    public async Task 较大可压文件往返一致且确实变小()
    {
        var payload = new byte[4 * 1024 * 1024];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)"FileBox7z"[i % 9];
        }

        var source = WriteSourceFile("big/大文件.bin", payload);
        var destination = InRoot("big.7z");

        await _writer.CreateAsync([FileEntry(source, "大文件.bin")], destination);

        var files = ReadArchive(destination, out _);
        Assert.Equal(payload, files["大文件.bin"]);
        Assert.True(
            new FileInfo(destination).Length < payload.Length / 4,
            "LZMA 应该把高度可压的数据显著压小。");
    }

    // ─────────────────────────────────────────────────────────────
    // 2. 零条目 / 纯空流
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task 零条目归档仍能被独立读取()
    {
        var destination = InRoot("empty.7z");
        await _writer.CreateAsync([], destination);

        Assert.True(File.Exists(destination));
        var bytes = await File.ReadAllBytesAsync(destination);
        Assert.Equal(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }, bytes[..6]);

        var files = ReadArchive(destination, out var directories);
        Assert.Empty(files);
        Assert.Empty(directories);

        // 生产侧的校验服务也要能读
        var check = await new ArchiveCheckService().CheckAsync(destination);
        Assert.Equal(0, check.Files);
        Assert.Equal(0, check.Bytes);
    }

    [Fact]
    public async Task 只有目录和空文件时不写流信息但仍可读()
    {
        var empty = WriteSourceFile("only/empty.txt", []);
        var dir = Directory.CreateDirectory(InRoot("only/dir")).FullName;
        var destination = InRoot("only-empty.7z");

        await _writer.CreateAsync([DirEntry(dir, "empty-dir"), FileEntry(empty, "empty.txt")], destination);

        var files = ReadArchive(destination, out var directories);
        Assert.Equal(new[] { "empty-dir" }, directories);
        Assert.Empty(files["empty.txt"]);

        // 没有非空文件 → 不写 kMainStreamsInfo，NextHeader 直接是 01 kHeader + 05 kFilesInfo
        var bytes = await File.ReadAllBytesAsync(destination);
        var header = bytes[(32 + (int)ReadUInt64LE(bytes, 12))..];
        Assert.Equal(0x01, header[0]);
        Assert.Equal(0x05, header[1]);
    }

    // ─────────────────────────────────────────────────────────────
    // 3. 结构与字节布局
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task 签名头与主结构符合7z官方布局()
    {
        var source = WriteSourceText("struct.txt", new string('A', 1000));
        var destination = InRoot("struct.7z");
        await _writer.CreateAsync([FileEntry(source, "struct.txt")], destination);

        var bytes = await File.ReadAllBytesAsync(destination);

        Assert.Equal(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }, bytes[..6]);
        Assert.Equal(0, bytes[6]); // Major
        Assert.Equal(4, bytes[7]); // Minor

        var nextHeaderOffset = ReadUInt64LE(bytes, 12);
        var nextHeaderSize = ReadUInt64LE(bytes, 20);
        var nextHeaderCrc = (uint)ReadUInt64LE(bytes, 28) & 0xFFFFFFFFu;

        // StartHeaderCRC = CRC32(NextHeaderOffset + NextHeaderSize + NextHeaderCRC)
        Assert.Equal(Crc32Of(bytes[12..32]), (uint)ReadUInt64LE(bytes, 8) & 0xFFFFFFFFu);
        // NextHeaderOffset 以签名头之后为基准
        Assert.Equal((ulong)(bytes.Length - 32 - (int)nextHeaderSize), nextHeaderOffset);
        // NextHeaderCRC = CRC32(NextHeader)
        Assert.Equal(Crc32Of(bytes[(32 + (int)nextHeaderOffset)..(32 + (int)nextHeaderOffset + (int)nextHeaderSize)]), nextHeaderCrc);

        var header = bytes[(32 + (int)nextHeaderOffset)..(32 + (int)nextHeaderOffset + (int)nextHeaderSize)];

        // 01 kHeader | 04 kMainStreamsInfo | 06 kPackInfo | PackPos=0 | NumPackStreams=1 | 09 kSize
        Assert.Equal(new byte[] { 0x01, 0x04, 0x06, 0x00, 0x01, 0x09 }, header[..6]);

        // 单个 LZMA coder：NumCoders=1 | flags=0x23 | 03 01 01 | propsSize=5 | 1 MB 字典
        var coder = new byte[] { 0x01, 0x23, 0x03, 0x01, 0x01, 0x05, 0x5D, 0x00, 0x00, 0x10, 0x00 };
        Assert.True(IndexOf(header, coder) >= 0, "NextHeader 应包含固定的 LZMA coder 描述（1 MB 字典）。");

        // 补的 SubStreamsInfo：08 kSubStreamsInfo | 0D kNumUnPackStream | 01 | 00
        Assert.True(
            IndexOf(header, new byte[] { 0x08, 0x0D, 0x01, 0x00 }) >= 0,
            "NextHeader 应包含 SharpCompress 读取所必需的 kSubStreamsInfo。");

        // MTime：源文件的 FILETIME 应原样写进 FilesInfo
        var fileTime = BitConverter.GetBytes((ulong)File.GetLastWriteTimeUtc(source).ToFileTimeUtc());
        Assert.True(IndexOf(header, fileTime) >= 0, "NextHeader 应带上源文件的最后修改时间。");
    }

    // ─────────────────────────────────────────────────────────────
    // 4. 拒绝规则
    // ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/../b.txt")]
    [InlineData("/abs.txt")]
    [InlineData("C:/windows/system32.txt")]
    [InlineData("a//b.txt")]
    [InlineData("a/")]
    [InlineData("a\\..\\b.txt")]
    [InlineData("CON")]
    [InlineData("con.txt")]
    [InlineData("资料/COM1.log")]
    [InlineData("a:b.txt")]
    [InlineData("")]
    public async Task 危险归档名一律拒绝(string archiveName)
    {
        var source = WriteSourceText("ok.txt", "ok");
        var destination = InRoot("bad-name.7z");

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            _writer.CreateAsync([FileEntry(source, archiveName)], destination));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp.7z"));
    }

    [Fact]
    public async Task 来源不存在时拒绝且不留临时文件()
    {
        var destination = InRoot("missing.7z");

        await Assert.ThrowsAsync<IOException>(() =>
            _writer.CreateAsync([FileEntry(InRoot("不存在.txt"), "不存在.txt")], destination));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp.7z"));
    }

    [Fact]
    public async Task 声明为文件但来源是目录时拒绝()
    {
        var dir = Directory.CreateDirectory(InRoot("is-dir")).FullName;
        var destination = InRoot("wrong-kind.7z");

        await Assert.ThrowsAsync<IOException>(() =>
            _writer.CreateAsync([FileEntry(dir, "is-dir")], destination));

        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task 来源是重解析点时拒绝()
    {
        var target = Directory.CreateDirectory(InRoot("real")).FullName;
        var file = WriteSourceText("real/a.txt", "a");
        var link = InRoot("linkdir");

        using var fixture = new ArchiveTestLink(link, target);

        var destination = InRoot("reparse.7z");

        // 直接以链接目录为来源
        await Assert.ThrowsAsync<IOException>(() =>
            _writer.CreateAsync([DirEntry(link, "linkdir")], destination));

        // 经链接读到文件：叶子不是重解析点，但祖先检查必须拦下
        await Assert.ThrowsAsync<IOException>(() =>
            _writer.CreateAsync([FileEntry(Path.Combine(link, "a.txt"), "a.txt")], destination));

        Assert.True(File.Exists(file));
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task 忽略大小写的重名被拒绝()
    {
        var source = WriteSourceText("dup.txt", "dup");
        var destination = InRoot("dup.7z");

        await Assert.ThrowsAsync<IOException>(() =>
            _writer.CreateAsync([FileEntry(source, "A.txt"), FileEntry(source, "a.txt")], destination));

        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task 目录与文件同名被拒绝()
    {
        var source = WriteSourceText("same.txt", "same");
        var dir = Directory.CreateDirectory(InRoot("same-dir")).FullName;
        var destination = InRoot("same-name.7z");

        await Assert.ThrowsAsync<IOException>(() =>
            _writer.CreateAsync([DirEntry(dir, "x"), FileEntry(source, "X")], destination));

        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task 文件与上级目录冲突被拒绝_文件在后()
    {
        var source = WriteSourceText("x.txt", "x");
        var destination = InRoot("conflict-a.7z");

        await Assert.ThrowsAsync<IOException>(() =>
            _writer.CreateAsync([FileEntry(source, "a"), FileEntry(source, "a/b.txt")], destination));

        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task 文件与上级目录冲突被拒绝_文件在前()
    {
        var source = WriteSourceText("x.txt", "x");
        var destination = InRoot("conflict-b.7z");

        await Assert.ThrowsAsync<IOException>(() =>
            _writer.CreateAsync([FileEntry(source, "a/b.txt"), FileEntry(source, "a")], destination));

        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task 超过条目上限时拒绝()
    {
        var source = WriteSourceText("limit.txt", "limit");
        var entries = Enumerable.Range(0, SevenZipPrototypeWriter.MaxEntries + 1)
            .Select(i => FileEntry(source, $"f{i:D5}.txt"))
            .ToList();
        var destination = InRoot("too-many.7z");

        await Assert.ThrowsAsync<IOException>(() => _writer.CreateAsync(entries, destination));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp.7z"));
    }

    // ─────────────────────────────────────────────────────────────
    // 5. 目标保护与取消清理
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task 已有目标不会被覆盖()
    {
        var source = WriteSourceText("keep.txt", "新内容");
        var destination = InRoot("exists.7z");
        var original = Encoding.UTF8.GetBytes("原有内容，不能被覆盖");
        await File.WriteAllBytesAsync(destination, original);

        await Assert.ThrowsAsync<IOException>(() =>
            _writer.CreateAsync([FileEntry(source, "keep.txt")], destination));

        Assert.Equal(original, await File.ReadAllBytesAsync(destination));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp.7z"));
    }

    [Fact]
    public async Task 预取消不创建任何输出()
    {
        var source = WriteSourceText("cancel.txt", new string('x', 200_000));
        var destination = InRoot("pre-cancel.7z");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _writer.CreateAsync([FileEntry(source, "cancel.txt")], destination, null, cancellation.Token));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp.7z"));
    }

    [Fact]
    public async Task 进度触发取消会清理临时文件()
    {
        var payload = new byte[512 * 1024];
        Array.Fill(payload, (byte)0x5A);
        var source = WriteSourceFile("cancel-big.bin", payload);
        var destination = InRoot("progress-cancel.7z");

        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(value =>
        {
            if (value > 0)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _writer.CreateAsync([FileEntry(source, "cancel-big.bin")], destination, progress, cancellation.Token));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp.7z"));
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}