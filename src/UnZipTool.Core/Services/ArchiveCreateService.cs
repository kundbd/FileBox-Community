using System.IO;
using SharpCompress.Common;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Writers;
using SharpCompress.Writers.GZip;
using SharpCompress.Writers.Tar;
using SharpCompress.Writers.Zip;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 普通压缩使用 SharpCompress，加密 ZIP 使用 SharpZipLib AES-256。
/// 7z 由独立的托管写入器处理，无需安装或捆绑 7-Zip。
///
/// 实现要点：
///   · 进度按**已读入原始字节数**上报。按文件数上报的话，压一个 2GB 的文件
///     会长时间停在 0%，用户会以为程序卡死；
///   · 目录递归时按相对路径写入，避免把整条本地路径（含用户名）打进包里；
///   · 输出文件先写临时文件，成功后再替换目标——中途失败不会留下半个坏包。
/// </summary>
public sealed class ArchiveCreateService : IArchiveCreateService
{
    /// <summary>单次读取缓冲区。64KB 是 IO 吞吐与内存占用的常见平衡点。</summary>
    private const int BufferSize = 64 * 1024;
    internal const string NoEntriesMessage = "所选的文件夹里没有可压缩的文件或子目录。请勾选“包含根目录”打包空文件夹。";

    /// <inheritdoc />
    public (int FileCount, long TotalBytes) EstimateWorkload(
        IReadOnlyList<string> sourcePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);

        var count = 0;
        long total = 0;

        foreach (var path in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArchivePathGuard.ValidateRoot(path);
            if (File.Exists(path))
            {
                count = checked(count + 1);
                total = checked(total + new FileInfo(path).Length);
            }
            else if (Directory.Exists(path))
            {
                foreach (var file in EnumerateFilesSafe(path, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    count = checked(count + 1);
                    total = checked(total + new FileInfo(file).Length);
                }
            }
        }

        return (count, total);
    }

    /// <inheritdoc />
    public async Task<ArchiveCreateResult> CreateAsync(
        ArchiveCreateOptions options,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(options.SourcePaths);
        options = options with { SourcePaths = options.SourcePaths.ToArray() };
        using var pulse = new ArchiveProgressPulse(progress, cancellationToken);
        await Task.Run(() => Validate(options, cancellationToken), cancellationToken).ConfigureAwait(false);
        var result = options.Format == ArchiveWriteFormat.SevenZip
            ? await new SevenZipCreateService().CreateAsync(options, pulse, cancellationToken).ConfigureAwait(false)
            : await Task.Run(() => CreateCore(options, pulse, cancellationToken), cancellationToken).ConfigureAwait(false);
        pulse.Complete();
        return result;
    }

    // ───────────────────────────── 参数校验 ─────────────────────────────

    private static void Validate(ArchiveCreateOptions options, CancellationToken token)
    {
        if (!string.IsNullOrEmpty(options.Password) && options.Format != ArchiveWriteFormat.Zip)
            throw new ArgumentException("只有 ZIP 支持设置密码，请改用 ZIP 或清除密码。", nameof(options));
        if (string.IsNullOrWhiteSpace(options.DestinationPath))
        {
            throw new ArgumentException("输出路径不能为空。", nameof(options));
        }

        if (options.SourcePaths.Count == 0)
        {
            throw new ArgumentException("至少要选择一个要压缩的文件或文件夹。", nameof(options));
        }

        if (options.VolumeSizeBytes < 0) throw new ArgumentOutOfRangeException(nameof(options.VolumeSizeBytes));
        var destination = Path.GetFullPath(options.DestinationPath);
        ArchivePathGuard.ValidateFile(destination);
        foreach (var source in options.SourcePaths)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(source) || !(File.Exists(source) || Directory.Exists(source)))
                throw new ArgumentException($"找不到来源文件或目录：{source}", nameof(options));
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
            ArchivePathGuard.ValidateRoot(full);
            if (full.Equals(destination, StringComparison.OrdinalIgnoreCase) ||
                (options.IsSplit && MultiVolumeStream.IsVolumePart(full) &&
                 ArchiveInput.GetFirstVolumePath(full).Equals(destination + ".001", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("输出文件或分卷不能覆盖来源，请换一个保存位置。", nameof(options));
            if (!Directory.Exists(full)) continue;
            var prefix = Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
            if (destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"输出文件不能放在要压缩的文件夹里面（{Path.GetFileName(source)}），请换一个位置。", nameof(options));
        }

        // 单文件格式：明确报错，而不是静默只压第一个 —— 后者会让用户以为全压进去了
        if (ArchiveWriteFormats.IsSingleFileOnly(options.Format))
        {
            if (options.SourcePaths.Count > 1 || options.SourcePaths.Any(Directory.Exists))
            {
                throw new ArgumentException(
                    $"{ArchiveWriteFormats.DisplayName(options.Format)} 只能压缩单个文件，"
                    + "多个文件或文件夹请改用 ZIP 或 tar.gz。",
                    nameof(options));
            }
        }
    }

    // ───────────────────────────── 核心流程 ─────────────────────────────

    private static ArchiveCreateResult CreateCore(
        ArchiveCreateOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var destination = Path.GetFullPath(options.DestinationPath);
        var target = ArchiveOutputTarget.Capture(destination);
        if (!options.IsSplit) options.ApprovedOutputs?.Verify(target);
        // 先统计总量，用于把进度换算成百分比
        var (fileCount, totalBytes) = new ArchiveCreateService().EstimateWorkload(
            options.SourcePaths, cancellationToken);

        // A directory-only tree has no regular-file payload for ZIP AES to
        // encrypt. Never present its visible names as a password-protected ZIP.
        if (fileCount == 0 && !string.IsNullOrEmpty(options.Password))
            throw new ArchiveServiceException("普通 ZIP 只加密文件内容。仅打包空目录时，请开启文件名保护或清除密码。");

        var destinationDirectory = Path.GetDirectoryName(destination)!;
        ArchivePathGuard.ValidateFile(destination);
        Directory.CreateDirectory(destinationDirectory);

        if (options.IsSplit)
        {
            return WriteSplitArchive(options, destination, fileCount, totalBytes, progress, cancellationToken);
        }

        // Only clean up a file we created. A user's adjacent .part file may be unrelated.
        var tempPath = Path.Combine(destinationDirectory, $".filebox-{Guid.NewGuid():N}.part");
        var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        string? identity = null;
        try
        {
            try { WriteArchive(options, output, fileCount, totalBytes, progress, cancellationToken); }
            finally { identity = FileIdentity.CloseAndCapture(output); }

            cancellationToken.ThrowIfCancellationRequested();
            target.Publish(tempPath, identity);
            identity = null;
            progress?.Report(100);
        }
        catch
        {
            if (identity is not null && File.Exists(tempPath))
            {
                try { StagedFiles.RemoveUnchangedFile(tempPath, identity); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    // Preserve the original archive error and the unverified file.
                }
            }
            throw;
        }

        return new ArchiveCreateResult(
            destination,
            fileCount,
            totalBytes,
            new FileInfo(destination).Length);
    }

    /// <summary>
    /// 分卷打包：边写边切，全部完成后统一改名。
    ///
    /// 分卷是**纯字节切分**，与压缩格式无关，因此五种可写格式全都自动支持。
    /// </summary>
    private static ArchiveCreateResult WriteSplitArchive(
        ArchiveCreateOptions options,
        string destination,
        int fileCount,
        long totalBytes,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var splitting = new SplittingStream(destination, options.VolumeSizeBytes, options.ApprovedOutputs);

        try
        {
            if (!string.IsNullOrEmpty(options.Password))
            {
                // AES ZIP needs seekable output for headers our reader can consume.
                var stagingPath = Path.Combine(Path.GetDirectoryName(destination)!, $".filebox-aes-{Guid.NewGuid():N}.part");
                using var staging = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, BufferSize, FileOptions.DeleteOnClose);
                WriteArchive(options, staging, fileCount, totalBytes, progress, cancellationToken);
                staging.Position = 0;
                var buffer = new byte[BufferSize];
                int count;
                while ((count = staging.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    splitting.Write(buffer, 0, count);
                }
            }
            else WriteArchive(options, splitting, fileCount, totalBytes, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            splitting.Commit(cancellationToken);
            progress?.Report(100);
        }
        catch
        {
            splitting.Discard();
            throw;
        }

        var volumes = splitting.VolumePaths.ToArray();

        // 压缩包的"体积"是各卷之和，不是某一卷的大小 ——
        // 否则界面上会显示成"3 MB → 0.1 MB（省 97%）"这种荒唐的压缩率
        var archiveBytes = volumes.Sum(static path => new FileInfo(path).Length);

        return new ArchiveCreateResult(
            destination,
            fileCount,
            totalBytes,
            archiveBytes,
            volumes);
    }

    private static void WriteArchive(
        ArchiveCreateOptions options,
        Stream output,
        int fileCount,
        long totalBytes,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (options.Format == ArchiveWriteFormat.Gz && totalBytes == 0)
        {
            // A zero-length entry still requires a gzip member and a final empty DEFLATE block.
            var source = options.SourcePaths[0];
            using var lease = File.OpenRead(source);
            if (lease.Length != 0) throw new IOException("来源文件在压缩期间发生变化，请重试。");
            var header = new byte[] { 0x1f, 0x8b, 8, 8, 0, 0, 0, 0, 0, 3 };
            var seconds = new DateTimeOffset(File.GetLastWriteTimeUtc(source)).ToUnixTimeSeconds();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4),
                (uint)Math.Clamp(seconds, 0, uint.MaxValue));
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(header);
            output.Write(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(source)));
            output.WriteByte(0);
            output.Write(new byte[] { 3, 0 });
            output.Write(new byte[8]); // CRC32 = 0; ISIZE = 0.
            progress?.Report(99);
            return;
        }
        long processed = 0;
        var writtenFiles = 0;
        var hasDirectoryEntry = false;
        var names = new ArchiveNameIndex();
        var lastReported = -1.0;
        var encrypted = !string.IsNullOrEmpty(options.Password);
        using var writer = encrypted ? null : CreateWriter(output, options);
        var encryptedWriter = encrypted ? new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(output)
        {
            IsStreamOwner = false,
            Password = options.Password,
            UseZip64 = ICSharpCode.SharpZipLib.Zip.UseZip64.Dynamic
        } : null;
        encryptedWriter?.SetLevel(options.Level switch
        {
            ArchiveCompressionLevel.Fast => 1,
            ArchiveCompressionLevel.Maximum => 9,
            _ => 6
        });
        try
        {
            void WriteFile(string file, string name)
            {
                ArchivePathGuard.ValidateRoot(file);
                names.Reserve(name);
                writtenFiles = checked(writtenFiles + 1);
                if (encryptedWriter is null)
                {
                    WriteOne(writer!, file, name, options, cancellationToken,
                        bytes => ReportProgress(progress, processed + bytes, totalBytes, ref lastReported));
                    return;
                }
                cancellationToken.ThrowIfCancellationRequested();
                using var input = File.OpenRead(file);
                encryptedWriter.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry(name)
                {
                    AESKeySize = 256, Size = input.Length,
                    DateTime = File.GetLastWriteTime(file), IsUnicodeText = true
                });
                var buffer = new byte[BufferSize];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    encryptedWriter.Write(buffer, 0, read);
                    var readBytes = processed + input.Position;
                    ReportProgress(progress, readBytes, totalBytes, ref lastReported);
                }
                cancellationToken.ThrowIfCancellationRequested();
                encryptedWriter.CloseEntry();
            }

            foreach (var source in options.SourcePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (File.Exists(source))
                {
                    WriteFile(source, Path.GetFileName(source));
                    processed = checked(processed + new FileInfo(source).Length);
                    ReportProgress(progress, processed, totalBytes, ref lastReported);
                    continue;
                }

                if (!Directory.Exists(source)) throw new FileNotFoundException("压缩时来源已不存在。", source);

                var root = new DirectoryInfo(source);
                var rootPrefix = options.IncludeRootFolder ? root.Name + "/" : string.Empty;

                void WriteEmptyDirectory(DirectoryInfo directory)
                {
                    var relative = Path.GetRelativePath(root.FullName, directory.FullName).Replace('\\', '/');
                    var name = relative == "." ? rootPrefix.TrimEnd('/') : rootPrefix + relative;
                    if (name.Length == 0) return;
                    names.Reserve(name, directory: true);
                    hasDirectoryEntry = true;
                    if (encryptedWriter is null)
                    {
                        writer!.WriteDirectory(name, directory.LastWriteTime);
                        return;
                    }

                    // The standard ZIP central directory already exposes names.
                    // No payload or password header belongs to an empty directory.
                    encryptedWriter.Password = null;
                    encryptedWriter.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry(name + "/")
                    {
                        DateTime = directory.LastWriteTime, Size = 0, IsUnicodeText = true
                    });
                    encryptedWriter.CloseEntry();
                    encryptedWriter.Password = options.Password;
                }

                foreach (var file in EnumerateFilesSafe(root.FullName, cancellationToken, WriteEmptyDirectory))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // 相对路径：绝不把整条本地路径（含用户名）打进包里
                    var relative = Path.GetRelativePath(root.FullName, file).Replace('\\', '/');
                    var entryName = rootPrefix + relative;

                    WriteFile(file, entryName);
                    processed = checked(processed + new FileInfo(file).Length);
                    ReportProgress(progress, processed, totalBytes, ref lastReported);
                }
            }

            if (writtenFiles != fileCount || processed != totalBytes)
                throw new IOException("来源目录在压缩期间发生变化，请重新选择后重试。");
            if (writtenFiles == 0 && !hasDirectoryEntry)
                throw new ArchiveServiceException(NoEntriesMessage);
            progress?.Report(99);
        }
        finally
        {
            try { encryptedWriter?.Dispose(); }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                // Closing an incomplete AES entry can throw; retain the original cancellation.
            }
        }
    }

    private static void WriteOne(IWriter writer, string filePath, string entryName, ArchiveCreateOptions options,
        CancellationToken token, Action<long> bytesRead)
    {
        try
        {
            using var input = new ArchiveReadStream(new FileStream(filePath, FileMode.Open, FileAccess.Read,
                FileShare.Read, BufferSize, FileOptions.SequentialScan), token, bytesRead);
            if (writer is ZipWriter zip)
            {
                zip.Write(entryName, input, new ZipWriterEntryOptions
                {
                    CompressionType = CompressionType.Deflate,
                    CompressionLevel = (int)MapDeflate(options.Level),
                    ModificationDateTime = File.GetLastWriteTime(filePath)
                });
                return;
            }

            writer.Write(entryName, input, options.Format == ArchiveWriteFormat.Gz
                ? File.GetLastWriteTimeUtc(filePath) : File.GetLastWriteTime(filePath));
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ArchiveServiceException($"没有权限读取 {Path.GetFileName(filePath)}。", ex);
        }
        catch (IOException ex)
        {
            var reason = (ex.HResult & 0xffff) switch
            {
                32 or 33 => $"{Path.GetFileName(filePath)} 正被其他程序占用，请关闭后重试。",
                39 or 112 => "磁盘剩余空间不足，未能创建压缩包。",
                _ => $"无法打包 {Path.GetFileName(filePath)}。{ex.Message}"
            };
            throw new ArchiveServiceException(reason, ex);
        }
    }

    private static void ReportProgress(
        IProgress<double>? progress, long processed, long totalBytes, ref double lastReported)
    {
        if (progress is null || totalBytes <= 0)
        {
            return;
        }

        var percent = processed * 100.0 / totalBytes;

        // 只在整数百分比变化时上报：大文件会触发海量回调，逐字节上报会拖慢打包
        if (Math.Floor(percent) > lastReported)
        {
            lastReported = Math.Floor(percent);
            progress.Report(Math.Min(percent, 99.0));   // 100 留给收尾，避免提前显示完成
        }
    }

    // ───────────────────────────── 写入器 ─────────────────────────────

    /// <summary>
    /// 按格式创建写入器。
    /// 每种格式的选项类型不同，且部分选项只能通过构造函数传入，因此这里逐个分支。
    ///
    /// ⚠️ 全部设为 <c>LeaveStreamOpen = true</c>：流的生命周期归调用方。
    /// 对分卷尤其关键 —— 写入器若把 <see cref="SplittingStream"/> 一起释放，
    /// 那个流会认为"没 Commit 就结束 = 失败"，把刚写好的卷全删掉。
    /// </summary>
    private static IWriter CreateWriter(Stream output, ArchiveCreateOptions options)
    {
        return options.Format switch
        {
            // SharpCompress 0.48 uses the default method in directory local headers
            // but always writes Store in their central records. Set Deflate per file.
            ArchiveWriteFormat.Zip => new ZipWriter(output,
                new ZipWriterOptions(CompressionType.None)
                {
                    // An explicit encoding sets the UTF-8 flag in both headers.
                    ArchiveEncoding = new ArchiveEncoding { Default = System.Text.Encoding.UTF8 },
                    LeaveStreamOpen = true,
                }),

            ArchiveWriteFormat.Tar => WriterFactory.OpenWriter(
                output,
                ArchiveType.Tar,
                new TarWriterOptions(CompressionType.None, finalizeArchiveOnClose: true)
                {
                    LeaveStreamOpen = true,
                }),

            // tar.* ：TarWriterOptions 的 compressionType 决定外层压缩，
            // 输出仍是 tar 结构，只是外面套了 gz / bz2 / xz
            ArchiveWriteFormat.TarGz => WriterFactory.OpenWriter(
                output,
                ArchiveType.Tar,
                new TarWriterOptions(CompressionType.GZip, finalizeArchiveOnClose: true)
                {
                    LeaveStreamOpen = true,
                }),

            ArchiveWriteFormat.TarBz2 => WriterFactory.OpenWriter(
                output,
                ArchiveType.Tar,
                new TarWriterOptions(CompressionType.BZip2, finalizeArchiveOnClose: true)
                {
                    LeaveStreamOpen = true,
                    Providers = ArchiveCompressionProviders.TarBz2Providers,
                }),

            // 单文件 gz：GZip 写入器没有归档结构，因此只能容纳一个条目
            ArchiveWriteFormat.Gz => WriterFactory.OpenWriter(
                output,
                ArchiveType.GZip,
                new GZipWriterOptions
                {
                    CompressionLevel = (int)MapDeflate(options.Level),
                    LeaveStreamOpen = true,
                }),

            _ => throw new ArgumentOutOfRangeException(
                nameof(options), options.Format, "不支持的输出格式。"),
        };
    }

    /// <summary>
    /// 把通用的三档压缩级别映射到 SharpCompress 的 Deflate 档位。
    ///
    /// 注意这里用的是 SharpCompress.Compressors.Deflate.CompressionLevel，
    /// 而不是 System.IO.Compression.CompressionLevel——两者同名但不同枚举，
    /// 混用会编译不过（ZipWriterOptions.DeflateCompressionLevel 要前者）。
    /// </summary>
    private static CompressionLevel MapDeflate(ArchiveCompressionLevel level)
        => level switch
        {
            ArchiveCompressionLevel.Fast => CompressionLevel.BestSpeed,
            ArchiveCompressionLevel.Maximum => CompressionLevel.BestCompression,
            _ => CompressionLevel.Default,
        };

    // ───────────────────────────── 辅助 ─────────────────────────────

    /// <summary>Do not follow links or silently omit inaccessible subdirectories.</summary>
    private static IEnumerable<string> EnumerateFilesSafe(string directory, CancellationToken token,
        Action<DirectoryInfo>? onEmptyDirectory = null)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(directory));
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            ArchivePathGuard.ValidateRoot(current.FullName);
            bool empty = true;
            foreach (var entry in current.EnumerateFileSystemInfos())
            {
                empty = false;
                token.ThrowIfCancellationRequested();
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"来源含目录链接或重解析点，已停止打包：{entry.Name}");
                if (entry is DirectoryInfo child) pending.Push(child);
                else yield return entry.FullName;
            }
            if (empty) onEmptyDirectory?.Invoke(current);
        }
    }
}
