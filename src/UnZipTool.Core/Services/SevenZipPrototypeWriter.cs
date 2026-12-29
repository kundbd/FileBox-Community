using System.IO;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Compressors.LZMA;
using UnZipTool.Core.IO;

namespace UnZipTool.Core.Services;

/// <summary>
/// 7z 写入器的一个条目。
///
/// <para><see cref="SourcePath"/> 是磁盘上的来源；<see cref="ArchiveName"/> 是包内的
/// 相对路径（可用 <c>/</c> 或 <c>\</c>，写入前统一转成 <c>/</c>）。</para>
///
/// <para><see cref="IsDirectory"/> 为 <see langword="true"/> 时表示一个目录条目：
/// 它在 7z 里是一条“空流（EmptyStream）”，不占任何打包数据，也不需要递归枚举 ——
/// 目录内容由调用方自己展开成条目。</para>
/// </summary>
public sealed record SevenZipPrototypeEntry(string SourcePath, string ArchiveName, bool IsDirectory = false);

/// <summary>
/// 7z 归档写入器（非固实：每个非空文件一条独立 LZMA 流）。
///
/// <para>**为什么自己写**：SharpCompress 0.48 虽然有 <c>SevenZipWriter</c>，
/// 但本项目要的是一份可审查、可控制字节布局的最小实现；压缩仍复用 SharpCompress 的
/// 托管 LZMA 编码器（<see cref="LzmaStream.Create(LzmaEncoderProperties, bool, Stream)"/>），
/// 不引入任何原生 7z.exe。</para>
///
/// <para>**格式**（依据官方 <c>DOC/7zFormat.txt</c>）：</para>
/// <code>
/// SignatureHeader (32 bytes)
///   '7' 'z' 0xBC 0xAF 0x27 0x1C | major 0 | minor 4 | StartHeaderCRC
///   NextHeaderOffset (base = 32) | NextHeaderSize | NextHeaderCRC
/// [PackedStreams]                      每个非空文件一段独立的 LZMA 数据
/// NextHeader
///   01 kHeader
///     04 kMainStreamsInfo               （只有存在非空文件时才写）
///       06 kPackInfo  { PackPos=0, NumPackStreams, 09 kSize[sizes], 0A kCRC(allDefined=1)[crcs], 00 }
///       07 kUnpackInfo{ 0B kFolder, NumFolders, External=0, 每个 folder: NumCoders=1,
///                       flags=0x23, methodID 03 01 01, PropsSize=5, props,
///                       0C kCodersUnPackSize[unpackSizes], 0A kCRC(allDefined=1)[crcs], 00 }
///       08 kSubStreamsInfo{ 0D kNumUnPackStream(全为 1), 00 }
///       00
///     05 kFilesInfo { NumFiles,
///                       0E kEmptyStream (bitvector, MSB first),
///                       0F kEmptyFile   (bitvector, 只有确实存在空文件时才写),
///                       11 kName (External=0 + UTF-16LE NUL 结尾名字),
///                       14 kMTime(AllAreDefined=1, External=0 + FILETIME),
///                       00 }
///     00 kEnd
/// </code>
///
/// <para>**与最初设想的差异（有意为之，必须保留）**：最初的布局把文件 CRC 只放在
/// UnpackInfo 的 folder 级 <c>kCRC</c> 里、完全不写 <c>kSubStreamsInfo</c>。
/// 但 SharpCompress 的 7z 读取器（<c>ArchiveReader.ReadStreamsInfo</c>）只在遇到
/// <c>kSubStreamsInfo</c> 时才填充 <c>_numUnpackStreamsVector</c>，缺了这一节会留下
/// null 并在 <c>ArchiveDatabase.Fill()</c> 里抛 NullReference。所以这里补了一个
/// 合法且最小的 <c>kSubStreamsInfo</c>（只写“每个 folder 一条子流”）。
/// folder 级 CRC 仍然照官方布局写在 UnpackInfo 里，7z.exe 可以据此校验；
/// 结构本身完全符合 7zFormat.txt（该节在规范里是可选 <c>[]</c> 的）。</para>
///
/// <para>**安全边界**：只接受普通文件与目录条目；拒绝来源 symlink/重解析点（含任一
/// 级祖先）、拒绝危险或不规范的归档名（绝对路径、<c>..</c>、空路径段、冒号、
/// Windows 保留名、忽略大小写的重复名、文件/上级目录冲突）；单次最多 10000 条。</para>
/// </summary>
public sealed class SevenZipPrototypeWriter
{
    /// <summary>非固实写入和写后复核需要在内存中保留流表与目录表，限制其峰值。</summary>
    public const int MaxEntries = 10_000;
    private const int MaxNameCharacters = 4096;
    private const int MaxNameTableBytes = 8 * 1024 * 1024;
    private static readonly UnicodeEncoding NameEncoding = new(false, false, true);

    /// <summary>固定 1 MB 字典（与需求一致，不随文件大小变化）。</summary>
    private const int DictionarySize = 1 << 20;

    /// <summary>固定 numFastBytes，与 <c>new LzmaEncoderProperties(false, 1 &lt;&lt; 20, 32)</c> 一致。</summary>
    private const int FastBytes = 32;

    /// <summary>固定 64 KB 拷贝缓冲；输入按块读取，绝不整文件缓存。</summary>
    private const int CopyBufferSize = 64 * 1024;

    private const int SignatureHeaderSize = 32;

    /// <summary>7z 魔数。</summary>
    private static readonly byte[] Magic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];

    /// <summary>LZMA 方法 ID（官方 <c>03 01 01</c>）。</summary>
    private static readonly byte[] LzmaMethodId = [0x03, 0x01, 0x01];



    /// <summary>
    /// 把 <paramref name="entries"/> 写成一个 7z 归档。
    ///
    /// <para>目标已存在时**不覆盖**；先写同目录的 GUID 临时 <c>.7z</c>，全部条目完成后
    /// 用 SharpCompress 重新读取并逐条核对 CRC，再以「不覆盖」方式 Move 到目标。
    /// 任何异常或取消都会删掉本次自己的临时文件。</para>
    /// </summary>
    /// <param name="entries">条目列表；顺序即包内顺序。</param>
    /// <param name="destination">目标 <c>.7z</c> 路径（已存在则抛 <see cref="IOException"/>）。</param>
    /// <param name="progress">按**输入字节**计的进度（0..100）。</param>
    /// <param name="token">取消令牌；读取与写出每块都检查。</param>
    public Task CreateAsync(
        IReadOnlyList<SevenZipPrototypeEntry> entries,
        string destination,
        IProgress<double>? progress = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        // Task.Run(…, token)：令牌已取消时任务直接是 Canceled，连临时文件都不会建。
        return Task.Run(() => Create(entries, destination, progress, token), token);
    }

    // ─────────────────────────────────────────────────────────────
    // 主流程
    // ─────────────────────────────────────────────────────────────

    private static void Create(
        IReadOnlyList<SevenZipPrototypeEntry> entries,
        string destination,
        IProgress<double>? progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        if (entries.Count > MaxEntries)
        {
            throw new IOException($"7z 元数据安全上限为 {MaxEntries} 个条目，已选择 {entries.Count} 个。大量文件请使用 ZIP。");
        }

        var destinationFull = Path.GetFullPath(destination);
        if (Directory.Exists(destinationFull))
        {
            throw new IOException("目标路径已存在同名目录，7z 写入器不会覆盖：" + destinationFull);
        }

        if (File.Exists(destinationFull))
        {
            throw new IOException("目标归档已存在，7z 写入器不会覆盖：" + destinationFull);
        }

        var directory = Path.GetDirectoryName(destinationFull);
        if (string.IsNullOrEmpty(directory))
        {
            throw new IOException("目标路径缺少上级目录：" + destinationFull);
        }

        ArchivePathGuard.ValidateFile(destinationFull);
        Directory.CreateDirectory(directory);

        // 先整体校验，避免写了一半才发现名字/来源有问题。
        var plan = BuildPlan(entries, token);

        var temp = Path.Combine(
            directory,
            $".filebox-{Guid.NewGuid():N}.tmp.7z");

        var published = false;
        try
        {
            var recorded = WriteArchive(plan, temp, progress, token);
            Validate(temp, plan, recorded, token);
            token.ThrowIfCancellationRequested();
            ArchivePathGuard.ValidateFile(destinationFull);
            ArchivePathGuard.ValidateFile(temp);

            // 两参数 File.Move 在目标已存在时抛 IOException —— 天然“不覆盖”。
            File.Move(temp, destinationFull);
            published = true;
            progress?.Report(100);
        }
        finally
        {
            if (!published)
            {
                TryDelete(temp);
            }
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 条目校验
    // ─────────────────────────────────────────────────────────────

    private sealed record PlannedEntry(
        string ArchiveName,
        string SourcePath,
        bool IsDirectory,
        long Length,
        DateTime LastWriteTimeUtc);

    private static List<PlannedEntry> BuildPlan(
        IReadOnlyList<SevenZipPrototypeEntry> entries,
        CancellationToken token)
    {
        var plan = new List<PlannedEntry>(entries.Count);
        var byName = new Dictionary<string, PlannedEntry>(StringComparer.OrdinalIgnoreCase);
        // 被别的条目当成上级目录用过的名字（不含自己）。
        var impliedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nameTableBytes = 1;

        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();

            if (entry is null)
            {
                throw new ArgumentException("条目列表里不能有空条目。", nameof(entries));
            }

            if (string.IsNullOrWhiteSpace(entry.SourcePath))
            {
                throw new ArgumentException("条目的来源路径不能为空。", nameof(entries));
            }

            var name = NormalizeArchiveName(entry.ArchiveName);
            nameTableBytes = checked(nameTableBytes + NameEncoding.GetByteCount(name) + 2);
            if (nameTableBytes > MaxNameTableBytes)
                throw new IOException("7z 名称表超过 8 MiB，已停止创建。");
            var source = Path.GetFullPath(entry.SourcePath);
            EnsureSafeSource(source, entry.IsDirectory);

            long length = 0;
            DateTime lastWrite;
            if (entry.IsDirectory)
            {
                lastWrite = Directory.GetLastWriteTimeUtc(source);
            }
            else
            {
                var info = new FileInfo(source);
                length = info.Length;
                lastWrite = info.LastWriteTimeUtc;
            }

            if (byName.ContainsKey(name))
            {
                throw new IOException("归档名冲突（忽略大小写后重复）：" + name);
            }

            // 这个名字已经作为别人的上级目录出现过，就不允许再是文件。
            if (!entry.IsDirectory && impliedDirectories.Contains(name))
            {
                throw new IOException("归档名冲突（同一路径既是文件又是他人的上级目录）：" + name);
            }

            foreach (var parent in EnumerateParents(name))
            {
                if (byName.TryGetValue(parent, out var parentEntry) && !parentEntry.IsDirectory)
                {
                    throw new IOException($"归档名冲突（{parent} 已被声明为文件，不能作为 {name} 的上级目录）。");
                }
            }

            foreach (var parent in EnumerateParents(name))
            {
                impliedDirectories.Add(parent);
            }

            var planned = new PlannedEntry(name, source, entry.IsDirectory, length, lastWrite);
            byName.Add(name, planned);
            plan.Add(planned);
        }

        return plan;
    }

    /// <summary>规范并校验归档名（反斜线先转正斜线）。</summary>
    private static string NormalizeArchiveName(string? archiveName)
    {
        var raw = (archiveName ?? string.Empty).Replace('\\', '/');

        if (raw.Length == 0 || raw.Length > MaxNameCharacters)
        {
            throw new ArgumentException("归档名须为 1 至 4096 个字符。", nameof(archiveName));
        }

        if (raw.Contains('\0'))
        {
            throw new ArgumentException("归档名不能包含 NUL 字符。", nameof(archiveName));
        }

        if (raw.Contains(':'))
        {
            throw new ArgumentException("归档名不能包含冒号（同时拒绝盘符与 NTFS 备用数据流）：" + archiveName, nameof(archiveName));
        }

        if (raw.StartsWith('/'))
        {
            throw new ArgumentException("归档名不能是绝对路径：" + archiveName, nameof(archiveName));
        }
        try { _ = NameEncoding.GetByteCount(raw); }
        catch (EncoderFallbackException ex) { throw new ArgumentException("归档名包含不完整的 Unicode 字符。", nameof(archiveName), ex); }

        foreach (var segment in raw.Split('/'))
        {
            if (segment.Length == 0)
            {
                throw new ArgumentException("归档名不能有空路径段（开头/结尾/连续的斜线）：" + archiveName, nameof(archiveName));
            }

            if (segment is "." or "..")
            {
                throw new ArgumentException("归档名不能包含 . 或 .. 路径段：" + archiveName, nameof(archiveName));
            }
            if (segment.EndsWith('.') || segment.EndsWith(' ') ||
                segment.Any(static c => c < 32 || "\"<>|*?".Contains(c)))
                throw new ArgumentException("归档名包含无效的 Windows 文件名：" + archiveName, nameof(archiveName));

            if (ArchivePathGuard.IsReservedDeviceName(segment))
            {
                throw new ArgumentException("归档名不能使用 Windows 保留名：" + archiveName, nameof(archiveName));
            }
        }

        return raw;
    }

    private static IEnumerable<string> EnumerateParents(string name)
    {
        var index = name.IndexOf('/');
        while (index > 0)
        {
            yield return name[..index];
            index = name.IndexOf('/', index + 1);
        }
    }

    /// <summary>来源必须是普通文件或真目录，且自己和所有祖先都不能是链接/重解析点。</summary>
    private static void EnsureSafeSource(string source, bool isDirectory)
    {
        var attributes = GetAttributes(source);

        if (isDirectory && (attributes & FileAttributes.Directory) == 0)
        {
            throw new IOException("条目声明为目录，但来源不是目录：" + source);
        }

        if (!isDirectory && (attributes & FileAttributes.Directory) != 0)
        {
            throw new IOException("条目声明为文件，但来源是目录：" + source);
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("7z 不处理链接或重解析点：" + source);
        }

        for (var current = Path.GetDirectoryName(source);
             !string.IsNullOrEmpty(current);
             current = Path.GetDirectoryName(current))
        {
            if ((GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("7z 不处理链接或重解析点：" + current);
            }

            if (Path.GetDirectoryName(current) == current)
            {
                break;
            }
        }
    }

    private static FileAttributes GetAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new IOException("来源路径不存在：" + path);
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 写归档
    // ─────────────────────────────────────────────────────────────

    private sealed record RecordedFile(string ArchiveName, long Length, uint Crc);

    private sealed record PackedStream(
        long PackedSize,
        uint PackedCrc,
        long UnpackSize,
        uint UnpackCrc,
        byte[] Properties);

    private static Dictionary<string, RecordedFile> WriteArchive(
        List<PlannedEntry> plan,
        string temp,
        IProgress<double>? progress,
        CancellationToken token)
    {
        var files = plan.Where(e => !e.IsDirectory && e.Length > 0).ToList();
        var totalInput = files.Sum(e => e.Length);

        using var output = new FileStream(
            temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, CopyBufferSize);

        // 先占位 32 字节签名头，最后回头覆写。
        output.Write(new byte[SignatureHeaderSize], 0, SignatureHeaderSize);

        var packed = new List<PackedStream>(files.Count);
        var recorded = new Dictionary<string, RecordedFile>(StringComparer.Ordinal);
        long processed = 0;

        progress?.Report(0);

        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();

            var result = CompressFile(output, file.SourcePath, token, read =>
            {
                processed += read;
                if (totalInput > 0)
                {
                    progress?.Report(Math.Min(90.0, 90.0 * processed / totalInput));
                }
            });

            packed.Add(result);
            recorded.Add(file.ArchiveName, new RecordedFile(file.ArchiveName, result.UnpackSize, result.UnpackCrc));
        }

        token.ThrowIfCancellationRequested();

        var nextHeader = BuildNextHeader(plan, packed);

        var nextHeaderOffset = output.Position - SignatureHeaderSize;
        output.Write(nextHeader, 0, nextHeader.Length);

        var signatureHeader = BuildSignatureHeader(
            (ulong)nextHeaderOffset,
            (ulong)nextHeader.Length,
            Crc32.Compute(nextHeader));

        output.Position = 0;
        output.Write(signatureHeader, 0, signatureHeader.Length);
        output.Flush();

        progress?.Report(90);
        return recorded;
    }

    /// <summary>压缩单个文件：输入按 64 KB 分块流式喂给 LZMA，同时算输入/输出 CRC。</summary>
    private static PackedStream CompressFile(
        Stream output,
        string source,
        CancellationToken token,
        Action<int> onRead)
    {
        var buffer = new byte[CopyBufferSize];
        var inputCrc = new Crc32();
        var sink = new Crc32WriteStream(output, token);
        long inputSize = 0;

        // 需求指定的编码器参数：eos=false（7z 用已知 unpack size 定位结尾，不写结束标记）。
        var encoderProperties = new LzmaEncoderProperties(false, DictionarySize, FastBytes);

        byte[] properties;
        using (var input = new FileStream(
                   source, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize,
                   FileOptions.SequentialScan))
        using (var lzma = LzmaStream.Create(encoderProperties, false, sink))
        {
            properties = lzma.Properties;

            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                inputCrc.Append(buffer.AsSpan(0, read));
                lzma.Write(buffer, 0, read);
                token.ThrowIfCancellationRequested();
                inputSize += read;
                onRead(read);
            }
        }

        return new PackedStream(sink.BytesWritten, sink.Crc, inputSize, inputCrc.Value, properties);
    }
    // ─────────────────────────────────────────────────────────────
    // NextHeader 组装
    // ─────────────────────────────────────────────────────────────

    private static byte[] BuildNextHeader(List<PlannedEntry> plan, List<PackedStream> packed)
    {
        using var header = new MemoryStream();

        header.WriteByte(0x01); // kHeader

        // 没有非空文件就没有任何流 —— MainStreamsInfo 在规范里是可选的，直接省略。
        if (packed.Count > 0)
        {
            WriteStreamsInfo(header, packed);
        }

        WriteFilesInfo(header, plan);

        header.WriteByte(0x00); // kEnd (Header)
        return header.ToArray();
    }

    private static void WriteStreamsInfo(Stream header, List<PackedStream> packed)
    {
        header.WriteByte(0x04); // kMainStreamsInfo

        // PackInfo
        header.WriteByte(0x06);
        WriteNumber(header, 0);                       // PackPos：打包数据从签名头之后开始
        WriteNumber(header, (ulong)packed.Count);     // NumPackStreams
        header.WriteByte(0x09);                       // kSize
        foreach (var stream in packed)
        {
            WriteNumber(header, (ulong)stream.PackedSize);
        }

        header.WriteByte(0x0A);                       // kCRC
        header.WriteByte(0x01);                       // AllAreDefined
        foreach (var stream in packed)
        {
            WriteUInt32(header, stream.PackedCrc);
        }

        header.WriteByte(0x00);                       // kEnd (PackInfo)

        // UnpackInfo
        header.WriteByte(0x07);                       // kUnPackInfo
        header.WriteByte(0x0B);                       // kFolder
        WriteNumber(header, (ulong)packed.Count);     // NumFolders
        header.WriteByte(0x00);                       // External = 0

        foreach (var stream in packed)
        {
            WriteNumber(header, 1);                   // NumCoders
            header.WriteByte(0x23);                   // CodecIdSize=3（0x03）| ThereAreAttributes（0x20）
            header.Write(LzmaMethodId, 0, LzmaMethodId.Length);
            WriteNumber(header, (ulong)stream.Properties.Length);
            header.Write(stream.Properties, 0, stream.Properties.Length);
        }

        header.WriteByte(0x0C);                       // kCodersUnPackSize
        foreach (var stream in packed)
        {
            WriteNumber(header, (ulong)stream.UnpackSize);
        }

        header.WriteByte(0x0A);                       // kCRC（folder 级）
        header.WriteByte(0x01);
        foreach (var stream in packed)
        {
            WriteUInt32(header, stream.UnpackCrc);
        }

        header.WriteByte(0x00);                       // kEnd (UnpackInfo)

        // SubStreamsInfo：每个 folder 恰好一条子流。
        // SharpCompress 的读取器要求这一节存在（否则 _numUnpackStreamsVector 为 null）。
        header.WriteByte(0x08);                       // kSubStreamsInfo
        header.WriteByte(0x0D);                       // kNumUnPackStream
        foreach (var _ in packed)
        {
            WriteNumber(header, 1);
        }

        header.WriteByte(0x00);                       // kEnd (SubStreamsInfo)

        header.WriteByte(0x00);                       // kEnd (StreamsInfo)
    }

    private static void WriteFilesInfo(Stream header, List<PlannedEntry> plan)
    {
        header.WriteByte(0x05);                       // kFilesInfo
        WriteNumber(header, (ulong)plan.Count);       // NumFiles

        var emptyStreams = plan.Where(e => e.IsDirectory || e.Length == 0).ToList();
        var emptyFiles = emptyStreams.Where(e => !e.IsDirectory).ToList();

        if (emptyStreams.Count > 0)
        {
            header.WriteByte(0x0E);                   // kEmptyStream
            var bits = new byte[(plan.Count + 7) / 8];
            for (var i = 0; i < plan.Count; i++)
            {
                if (plan[i].IsDirectory || plan[i].Length == 0)
                {
                    SetBit(bits, i);
                }
            }

            WriteNumber(header, (ulong)bits.Length);
            header.Write(bits, 0, bits.Length);
        }

        if (emptyFiles.Count > 0)
        {
            header.WriteByte(0x0F);                   // kEmptyFile（true = 空文件，false = 目录）
            var bits = new byte[(emptyStreams.Count + 7) / 8];
            for (var i = 0; i < emptyStreams.Count; i++)
            {
                if (!emptyStreams[i].IsDirectory)
                {
                    SetBit(bits, i);
                }
            }

            WriteNumber(header, (ulong)bits.Length);
            header.Write(bits, 0, bits.Length);
        }

        // 名字：External=0 + UTF-16LE NUL 结尾
        header.WriteByte(0x11);                       // kName
        var names = BuildNameTable(plan);
        WriteNumber(header, (ulong)names.Length);
        header.Write(names, 0, names.Length);

        // 修改时间：AllAreDefined=1, External=0 + FILETIME（REAL_UINT64）逐个
        header.WriteByte(0x14);                       // kMTime
        WriteNumber(header, (ulong)(2 + (8 * plan.Count)));
        header.WriteByte(0x01);                       // AllAreDefined
        header.WriteByte(0x00);                       // External
        foreach (var entry in plan)
        {
            WriteUInt64(header, (ulong)entry.LastWriteTimeUtc.ToFileTimeUtc());
        }

        header.WriteByte(0x00);                       // kEnd (FilesInfo)
    }

    private static byte[] BuildNameTable(List<PlannedEntry> plan)
    {
        using var table = new MemoryStream();
        table.WriteByte(0x00); // External = 0

        foreach (var entry in plan)
        {
            var bytes = NameEncoding.GetBytes(entry.ArchiveName);
            table.Write(bytes, 0, bytes.Length);
            table.WriteByte(0x00);
            table.WriteByte(0x00);
        }

        return table.ToArray();
    }

    private static void SetBit(byte[] bits, int index)
    {
        // MSB first
        bits[index >> 3] |= (byte)(0x80 >> (index & 7));
    }

    // ─────────────────────────────────────────────────────────────
    // SignatureHeader
    // ─────────────────────────────────────────────────────────────

    private static byte[] BuildSignatureHeader(ulong nextHeaderOffset, ulong nextHeaderSize, uint nextHeaderCrc)
    {
        var header = new byte[SignatureHeaderSize];
        Magic.CopyTo(header, 0);
        header[6] = 0;                 // Major
        header[7] = 4;                 // Minor

        WriteUInt64(header.AsSpan(12), nextHeaderOffset);
        WriteUInt64(header.AsSpan(20), nextHeaderSize);
        WriteUInt32(header.AsSpan(28), nextHeaderCrc);

        // StartHeaderCRC 覆盖 StartHeader 的 20 字节。
        WriteUInt32(header.AsSpan(8), Crc32.Compute(header.AsSpan(12, 20)));
        return header;
    }

    // ─────────────────────────────────────────────────────────────
    // 完成后的自校验
    // ─────────────────────────────────────────────────────────────

    private static void Validate(
        string path,
        List<PlannedEntry> plan,
        Dictionary<string, RecordedFile> recorded,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        using var input = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize,
            FileOptions.SequentialScan);

        using var archive = ArchiveFactory.OpenArchive(input, ArchiveTextEncoding.CreateReaderOptions());

        var entries = new Dictionary<string, IArchiveEntry>(StringComparer.Ordinal);
        var count = 0;
        foreach (var entry in archive.Entries)
        {
            count++;
            entries[(entry.Key ?? string.Empty).TrimEnd('/')] = entry;
        }

        if (count != plan.Count || entries.Count != plan.Count)
        {
            throw new InvalidDataException($"归档自校验失败：条目数 {count}（去重后 {entries.Count}）与预期 {plan.Count} 不一致。");
        }

        var buffer = new byte[CopyBufferSize];

        foreach (var expected in plan)
        {
            token.ThrowIfCancellationRequested();
            EnsureSafeSource(expected.SourcePath, expected.IsDirectory);
            if (!expected.IsDirectory &&
                (new FileInfo(expected.SourcePath).Length != expected.Length ||
                 File.GetLastWriteTimeUtc(expected.SourcePath) != expected.LastWriteTimeUtc))
                throw new IOException("来源文件在处理期间发生变化，未发布归档：" + expected.SourcePath);

            if (!entries.TryGetValue(expected.ArchiveName, out var entry))
            {
                throw new InvalidDataException("归档自校验失败：缺少条目 " + expected.ArchiveName);
            }

            if (entry.IsDirectory != expected.IsDirectory)
            {
                throw new InvalidDataException("归档自校验失败：目录标记不一致 " + expected.ArchiveName);
            }

            if (expected.IsDirectory || expected.Length == 0)
            {
                if (entry.Size != 0)
                {
                    throw new InvalidDataException("归档自校验失败：空条目大小不为 0 " + expected.ArchiveName);
                }

                continue;
            }

            if (entry.Size != expected.Length)
            {
                throw new InvalidDataException($"归档自校验失败：{expected.ArchiveName} 解出长度 {entry.Size} != {expected.Length}。");
            }

            var crc = new Crc32();
            long read = 0;
            using (var content = entry.OpenEntryStream())
            {
                int chunk;
                while ((chunk = content.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    crc.Append(buffer.AsSpan(0, chunk));
                    read += chunk;
                }
            }

            if (read != expected.Length || crc.Value != recorded[expected.ArchiveName].Crc)
            {
                throw new InvalidDataException("归档自校验失败：CRC 不一致 " + expected.ArchiveName);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            ArchivePathGuard.DeleteTemporaryFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不能盖掉真正的错误。
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 7z 变量长整数编码（官方 7zFormat.txt 的 UINT64）
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 写 7z 的 UINT64：首字节高位连续 1 的个数表示后面还有几个字节，
    /// 剩余低位是高位部分；<c>11111111</c> 表示再来 8 字节。小端存放。
    /// </summary>
    private static void WriteNumber(Stream stream, ulong value)
    {
        var data = new byte[9];
        data[0] = 0xFF;
        byte mask = 0x80;
        var length = 1;

        for (var i = 0; i < 8; i++)
        {
            if (value < mask)
            {
                var headerMask = (byte)((0xFF ^ mask) ^ (mask - 1u));
                data[0] = (byte)(value | headerMask);
                break;
            }

            data[length++] = (byte)(value & 0xFF);
            value >>= 8;
            mask >>= 1;
        }

        stream.Write(data, 0, length);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        stream.WriteByte((byte)value);
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 24));
    }

    private static void WriteUInt64(Stream stream, ulong value)
    {
        for (var i = 0; i < 8; i++)
        {
            stream.WriteByte((byte)(value >> (8 * i)));
        }
    }

    private static void WriteUInt32(Span<byte> span, uint value)
    {
        span[0] = (byte)value;
        span[1] = (byte)(value >> 8);
        span[2] = (byte)(value >> 16);
        span[3] = (byte)(value >> 24);
    }

    private static void WriteUInt64(Span<byte> span, ulong value)
    {
        for (var i = 0; i < 8; i++)
        {
            span[i] = (byte)(value >> (8 * i));
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 小工具
    // ─────────────────────────────────────────────────────────────

    /// <summary>标准 CRC-32（IEEE 802.3，反射，多项式 0xEDB88320）。</summary>
    private sealed class Crc32
    {
        private static readonly uint[] Table = BuildTable();
        private uint _value = 0xFFFFFFFF;

        public uint Value => _value ^ 0xFFFFFFFF;

        public void Append(ReadOnlySpan<byte> data)
        {
            var crc = _value;
            foreach (var b in data)
            {
                crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            }

            _value = crc;
        }

        public static uint Compute(ReadOnlySpan<byte> data)
        {
            var crc = new Crc32();
            crc.Append(data);
            return crc.Value;
        }

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                var entry = i;
                for (var bit = 0; bit < 8; bit++)
                {
                    entry = (entry & 1) != 0 ? 0xEDB88320u ^ (entry >> 1) : entry >> 1;
                }

                table[i] = entry;
            }

            return table;
        }
    }

    /// <summary>边写边算 CRC 与字节数的直通流（不缓存内容）。</summary>
    private sealed class Crc32WriteStream(Stream inner, CancellationToken token) : Stream
    {
        private readonly Crc32 _crc = new();

        public long BytesWritten { get; private set; }

        public uint Crc => _crc.Value;

        public override bool CanRead => false;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => true;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            inner.Write(buffer, offset, count);
            _crc.Append(buffer.AsSpan(offset, count));
            BytesWritten += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            inner.Write(buffer);
            _crc.Append(buffer);
            BytesWritten += buffer.Length;
        }

        public override void WriteByte(byte value)
        {
            token.ThrowIfCancellationRequested();
            inner.WriteByte(value);
            Span<byte> one = stackalloc byte[1];
            one[0] = value;
            _crc.Append(one);
            BytesWritten++;
        }

        public override void Flush() => inner.Flush();

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void SetLength(long value) => inner.SetLength(value);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
