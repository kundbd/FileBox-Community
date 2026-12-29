using System.IO;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Formats;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 基于 SharpCompress 的解压服务实现。
/// 支持格式：zip / rar / 7z / tar / tar.gz(.tgz) / tar.bz2(.tbz2) / tar.xz(.txz)，以及纯 gz / bz2 / xz 单文件流。
///
/// 格式检测由 <see cref="ArchiveFormatDetector"/> 完成（扩展名 + 魔数双重判断），
/// 打开 / 解压前先快速失败：不支持直接抛 <see cref="UnsupportedFormatException"/>。
///
/// ZIP、RAR、7z 先读取目录，固实压缩包再顺序解码。压缩 TAR 先逐项检查内层
/// 路径，再重开数据流。所有格式只在写入和校验成功后发布单个文件。
/// </summary>
public sealed class ArchiveService : IArchiveService
{
    private readonly bool _overwriteExisting;
    private readonly bool _requireAllSelected;
    private readonly OutputApproval? _approved;

    // Retain the original contract for callers which already confirmed replacement.
    public ArchiveService() : this(overwriteExisting: true) { }

    /// <param name="overwriteExisting">是否允许替换解压前已存在的目标文件。</param>
    /// <param name="requireAllSelected">列表过期或选中条目已不存在时，写入任何文件前停止。</param>
    /// <param name="approved">确认覆盖前记录的同名文件及其身份。不会扩大已确认的范围。</param>
    public ArchiveService(bool overwriteExisting, bool requireAllSelected = false, OutputApproval? approved = null)
    {
        _overwriteExisting = overwriteExisting;
        _requireAllSelected = requireAllSelected;
        _approved = approved;
    }

    /// <summary>SharpCompress 无法识别格式时抛出的 InvalidOperationException 特征文本。</summary>
    private const string UnknownFormatMessage = "Cannot determine compressed stream type";

    /// <inheritdoc />
    public bool IsSupportedFile(string filePath)
        => ArchiveFormatDetector.IsSupportedExtension(filePath);

    /// <inheritdoc />
    public IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path, string? password = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArchiveReadLimits.Token.ThrowIfCancellationRequested();
        ThrowIfFileMissing(path);

        if (PrivateZip.IsPrivate(path))
        {
            using var payload = PrivateZip.Open(path, password);
            return OpenArchive(payload.Path).Select(e => e with { IsEncrypted = true }).ToArray();
        }

        // 双重格式检测（魔数优先、扩展名兜底）：不支持时抛 UnsupportedFormatException
        ArchiveFormatDetector.Detect(path);
        using var expansion = ArchiveExpansionBudget.Begin(path);

        if (StandaloneCompressedFile.TryGetInfo(path, measureLength: true, out var streamEntry))
            return [streamEntry];

        if (UseTarReader(path))
            return ListEntriesWithReader(path, password);

        try
        {
            using var input = ArchiveInput.OpenRead(path);
            using var archive = ArchiveInput.OpenArchive(path, input, ArchiveTextEncoding.CreateReaderOptions(password));

            return ReadFileList(archive.Entries);
        }
        catch (InvalidOperationException ex) when (IsUnknownFormatError(ex))
        {
            // .tar.bz2 / .tar.xz / 纯 bz2 / xz：随机访问 API 无法识别，交给 Reader 兜底
            return ListEntriesWithReader(path, password);
        }
        catch (ArchiveOperationException ex) when (IsUnknownFormatError(ex))
        {
            return ListEntriesWithReader(path, password);
        }
        catch (CryptographicException ex)
        {
            throw new ArchiveEncryptedException(path, ex);
        }
        catch (InvalidFormatException ex) when (string.Equals(ex.Message, "bad password", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArchiveEncryptedException(path, ex);
        }
        catch (InvalidFormatException ex)
        {
            throw new CorruptedArchiveException(path, ex);
        }
        catch (IncompleteArchiveException ex)
        {
            // 多卷压缩包缺少分卷
            throw new CorruptedArchiveException(path, ex);
        }
        catch (Exception ex) when (ex is IOException or System.IO.InvalidDataException)
        {
            throw new CorruptedArchiveException(path, ex);
        }
        catch (ArchiveException ex)
        {
            // ─────────────────────────────────────────────────────────
            // 兜底：SharpCompress 的其余 ArchiveException。
            //
            // **这一条不能少。** 实测截断/损坏的 zip 抛的是
            // `ArchiveException("Failed to locate the Zip Header")` ——
            // 它不是 InvalidFormatException，也不继承 IOException，
            // 上面三个 catch 全都不匹配，于是**一路漏到界面**，
            // 用户看到的是英文技术信息（或直接崩）。
            //
            // 放在最后是因为 InvalidFormatException / IncompleteArchiveException
            // 都继承自它 —— 子类必须排在父类前面。
            // ─────────────────────────────────────────────────────────
            throw new CorruptedArchiveException(path, ex);
        }
        catch (SharpCompressException ex)
        {
            throw new CorruptedArchiveException(path, ex);
        }
    }

    /// <inheritdoc />
    public async Task ExtractToDirectoryAsync(
        string archivePath,
        string destDir,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        string? password = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destDir);
        ThrowIfFileMissing(archivePath);

        if (PrivateZip.IsPrivate(archivePath))
        {
            using var payload = await Task.Run(() => PrivateZip.Open(archivePath, password, cancellationToken), cancellationToken).ConfigureAwait(false);
            await ExtractToDirectoryAsync(payload.Path, destDir, progress, cancellationToken).ConfigureAwait(false);
            return;
        }

        // 双重格式检测（魔数优先、扩展名兜底）：不支持时抛 UnsupportedFormatException
        ArchiveFormatDetector.Detect(archivePath);

        // 解压是阻塞 IO，放到线程池执行，避免卡住调用方（UI）线程。
        using var pulse = new ArchiveProgressPulse(progress, cancellationToken);
        await Task.Run(
            () => { using var expansion = ArchiveExpansionBudget.Begin(archivePath);
                ExtractCore(archivePath, destDir, pulse, cancellationToken, password); },
            cancellationToken).ConfigureAwait(false);
        pulse.Complete();
    }

    /// <inheritdoc />
    public async Task ExtractEntryAsync(
        string archivePath,
        string entryKey,
        string destFilePath,
        CancellationToken cancellationToken = default,
        string? password = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(destFilePath);
        ThrowIfFileMissing(archivePath);

        if (PrivateZip.IsPrivate(archivePath))
        {
            using var payload = await Task.Run(() => PrivateZip.Open(archivePath, password, cancellationToken), cancellationToken).ConfigureAwait(false);
            await ExtractEntryAsync(payload.Path, entryKey, destFilePath, cancellationToken).ConfigureAwait(false);
            return;
        }

        // 双重格式检测（魔数优先、扩展名兜底）：不支持时抛 UnsupportedFormatException
        ArchiveFormatDetector.Detect(archivePath);

        // 单条目解压也是阻塞 IO（可能涉及解压整个流才能定位到目标条目），放线程池
        await Task.Run(
            () => { using var expansion = ArchiveExpansionBudget.Begin(archivePath);
                ExtractEntryCore(archivePath, entryKey, destFilePath, cancellationToken, password); },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ExtractEntriesAsync(
        string archivePath,
        string destDir,
        IReadOnlyCollection<string> entryKeys,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        string? password = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destDir);
        ArgumentNullException.ThrowIfNull(entryKeys);
        ThrowIfFileMissing(archivePath);

        if (PrivateZip.IsPrivate(archivePath))
        {
            using var payload = await Task.Run(() => PrivateZip.Open(archivePath, password, cancellationToken), cancellationToken).ConfigureAwait(false);
            await ExtractEntriesAsync(payload.Path, destDir, entryKeys, progress, cancellationToken).ConfigureAwait(false);
            return;
        }

        // 双重格式检测（魔数优先、扩展名兜底）：不支持时抛 UnsupportedFormatException
        ArchiveFormatDetector.Detect(archivePath);

        if (entryKeys.Count == 0)
        {
            progress?.Report(100);
            return;
        }

        // 阻塞 IO，放线程池
        using var pulse = new ArchiveProgressPulse(progress, cancellationToken);
        await Task.Run(
            () => { using var expansion = ArchiveExpansionBudget.Begin(archivePath);
                ExtractCore(archivePath, destDir, pulse, cancellationToken, password,
                    new HashSet<string>(entryKeys, StringComparer.Ordinal)); },
            cancellationToken).ConfigureAwait(false);
        pulse.Complete();
    }

    // ————————————————————————— 私有实现 —————————————————————————

    private void ExtractCore(string archivePath, string destDir, IProgress<double>? progress,
        CancellationToken ct, string? password, HashSet<string>? wanted = null)
    {
        ArchivePathGuard.ValidateRoot(destDir);
        Directory.CreateDirectory(destDir);

        try
        {
            if (StandaloneCompressedFile.TryGetInfo(archivePath, measureLength: false, out var streamEntry))
            {
                progress?.Report(0);
                if (_requireAllSelected && wanted is not null)
                    foreach (var name in wanted)
                        if (name != streamEntry.FileName) throw new ArchiveEntryNotFoundException(archivePath, name);
                if (wanted is null || wanted.Contains(streamEntry.FileName))
                    StandaloneCompressedFile.Write(archivePath, Path.Combine(destDir, streamEntry.FileName), ct, _overwriteExisting, _approved);
                progress?.Report(100);
                return;
            }
            if (UseTarReader(archivePath))
            {
                ExtractWithReader(archivePath, destDir, progress, ct, password, wanted);
                return;
            }

            using var input = ArchiveInput.OpenRead(archivePath);
            using var archive = ArchiveInput.OpenArchive(archivePath, input, ArchiveTextEncoding.CreateReaderOptions(password));

            // Check the complete directory before writing anything. A selection
            // still needs to detect aliases outside its exact spelling.
            var plan = ArchiveExtractionPlan.Inspect(destDir, archive.Entries, wanted, ct, _overwriteExisting, approved: _approved);
            if (_requireAllSelected) plan.RequireAllSelected(archivePath);
            var entries = archive.Entries.Where(e => !e.IsDirectory && plan.Wants(e.Key)).ToArray();

            // AES ZIP sequential reads can miss the next member. Authenticate
            // first, then locate each file through the central directory.
            if (archive.Type == ArchiveType.Zip && archive.Entries.Any(e => e.IsEncrypted))
                ZipAuthenticationValidator.Validate(archivePath, password, ct);

            plan.CreateDirectories(destDir, ct);
            if (entries.Length != 0)
            {
                // Solid files share decoder state. Reopening the decoder per
                // selected member would repeat the work for earlier entries.
                var sequential = archive.Type == ArchiveType.SevenZip &&
                    (wanted is null || entries.Length > 1 && archive.Entries.Any(e => e.IsSolid))
                    || archive.Type == ArchiveType.Rar && archive.IsSolid;
                if (sequential)
                    ExtractWithArchiveEntries(archive, destDir, progress, ct, plan);
                else
                    ExtractEntriesByArchive(entries, destDir, progress, ct, archive.Type == ArchiveType.Zip, plan);
            }
            plan.EnsureComplete();
        }
        catch (InvalidOperationException ex) when (IsUnknownFormatError(ex))
        {
            ExtractWithReader(archivePath, destDir, progress, ct, password, wanted);
        }
        catch (ArchiveOperationException ex) when (IsUnknownFormatError(ex))
        {
            ExtractWithReader(archivePath, destDir, progress, ct, password, wanted);
        }
        catch (InvalidFormatException ex) when (string.Equals(ex.Message, "bad password", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArchiveEncryptedException(archivePath, ex);
        }
        catch (InvalidFormatException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (IncompleteArchiveException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (CryptographicException ex)
        {
            // SharpCompress.Common.CryptographicException：条目加密且未提供密码
            throw new ArchiveEncryptedException(archivePath, ex);
        }
        catch (Exception ex) when (ex is IOException or System.IO.InvalidDataException)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }

        // 兜底：SharpCompress 其余 ArchiveException（截断/损坏包抛的
        // ArchiveException 不继承自上面任何一个，漏掉就会把英文异常抛给用户）。
        // 子类必须排在父类前，所以这条放最后。
        catch (ArchiveException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (SharpCompressException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
    }

    /// <summary>
    /// 整包解压：用 <see cref="IArchive.ExtractAllEntries"/> 做**一遍过的顺序读**。
    ///
    /// 固实压缩的多个文件共享数据块。连续读取只需解码一次，
    /// 逐个随机打开可能要反复从同一数据块的起点解码。
    /// </summary>
    private static void ExtractWithArchiveEntries(
        IArchive archive, string destDir, IProgress<double>? progress, CancellationToken ct, ArchiveExtractionPlan plan)
    {
        var total = plan.FileCount;
        progress?.Report(0);
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            if (!plan.BeginFile(reader.Entry)) continue;
            ValidateEntry(destDir, reader.Entry);
            ArchiveEntryWriter.WriteToDirectory(reader.Entry, reader.OpenEntryStream, destDir, ct, plan);
            progress?.Report((total - plan.FileCount) * 100.0 / total);
            if (plan.IsSelection && plan.FileCount == 0) break;
        }
    }

    private static void ExtractEntriesByArchive(IArchiveEntry[] entries, string destDir,
        IProgress<double>? progress, CancellationToken ct, bool zip, ArchiveExtractionPlan plan)
    {
        progress?.Report(0);
        using var closePipeline = zip && entries.Length >= 2 && !entries.Any(static e => e.IsEncrypted)
            ? ArchiveClosePipeline.TryBegin(destDir, ct) : null;
        for (var i = 0; i < entries.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = entries[i];
            if (!plan.BeginFile(entry)) throw new InvalidDataException("归档目录在读取时发生变化。");
            ValidateEntry(destDir, entry);
            ArchiveEntryWriter.WriteToDirectory(entry, entry.OpenEntryStream, destDir, ct, plan, zip);
            var percentage = (i + 1) * 100.0 / entries.Length;
            progress?.Report(closePipeline is null ? percentage : Math.Min(99.0, percentage));
        }
        closePipeline?.Complete();
    }

    /// <summary>
    /// 流式 API：Reader 是单向流，无法回读，因此先完整扫一遍统计文件数，
    /// 再重开一遍执行解压（对 tar.gz 等流格式是官方推荐的两遍做法）。
    /// </summary>
    private void ExtractWithReader(
        string archivePath, string destDir, IProgress<double>? progress, CancellationToken ct, string? password,
        HashSet<string>? wanted)
    {
        try
        {
            // Keep the archive open across both passes so it cannot be replaced
            // between validation and decoding on Windows.
            using var lease = ArchiveInput.OpenRead(archivePath);
            var plan = InspectReader(archivePath, password, destDir, ct, wanted);
            if (_requireAllSelected) plan.RequireAllSelected(archivePath);
            plan.CreateDirectories(destDir, ct);
            var total = plan.FileCount;
            if (total == 0) return;
            progress?.Report(0);
            using var logical = OpenLogicalReader(archivePath, password, ct);
            while (logical.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                var entry = logical.Entry;
                if (!plan.BeginFile(entry)) continue;
                ValidateEntry(destDir, entry);
                ArchiveEntryWriter.WriteToDirectory(entry, logical.OpenEntryStream, destDir, ct, plan);
                progress?.Report((total - plan.FileCount) * 100.0 / total);
            }
            logical.Complete(ct);
            plan.EnsureComplete();
        }
        catch (InvalidOperationException ex) when (IsUnknownFormatError(ex))
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (InvalidFormatException ex) when (string.Equals(ex.Message, "bad password", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArchiveEncryptedException(archivePath, ex);
        }
        catch (InvalidFormatException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (CryptographicException ex)
        {
            throw new ArchiveEncryptedException(archivePath, ex);
        }
        catch (Exception ex) when (ex is IOException or System.IO.InvalidDataException)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }

        // 兜底：SharpCompress 其余 ArchiveException（截断/损坏包抛的
        // ArchiveException 不继承自上面任何一个，漏掉就会把英文异常抛给用户）。
        // 子类必须排在父类前，所以这条放最后。
        catch (ArchiveException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (SharpCompressException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
    }

    /// <summary>
    /// 单条目解压的核心实现（双击预览用）。
    ///
    /// 沿用与整包解压一致的两层策略：
    ///   ① 随机访问 API —— zip / rar / 7z / tar / 纯 gz
    ///   ② 流式 API     —— 压缩 tar（.tar.gz 等）与随机访问打不开的格式
    ///
    /// **压缩 tar 必须走第 ② 层**：随机访问 API 打开 .tar.gz 只能看到外层 gzip 的
    /// 单个条目（Key 是 tar 文件名本身），拿它去比对用户点的内层文件名会误报"找不到"。
    /// </summary>
    private void ExtractEntryCore(
        string archivePath, string entryKey, string destFilePath, CancellationToken ct, string? password)
    {
        ct.ThrowIfCancellationRequested();

        var destDir = Path.GetDirectoryName(destFilePath);
        if (!string.IsNullOrEmpty(destDir))
        {
            ArchivePathGuard.ValidateTarget(destDir, Path.GetFileName(destFilePath), null, false, _overwriteExisting);
            Directory.CreateDirectory(destDir);
        }

        if (StandaloneCompressedFile.TryGetInfo(archivePath, measureLength: false, out var singleStream))
        {
            if (!string.Equals(singleStream.FileName, entryKey, StringComparison.Ordinal))
                throw new ArchiveEntryNotFoundException(archivePath, entryKey);
            StandaloneCompressedFile.Write(archivePath, destFilePath, ct, _overwriteExisting, _approved);
            return;
        }

        if (UseTarReader(archivePath))
        {
            ExtractEntryWithReader(archivePath, entryKey, destFilePath, ct, password);
            return;
        }

        try
        {
            using (var input = ArchiveInput.OpenRead(archivePath))
            using (var archive = ArchiveInput.OpenArchive(archivePath, input, ArchiveTextEncoding.CreateReaderOptions(password)))
            {
                var needsReader = archive.Type == ArchiveType.GZip && StandaloneCompressedFile.IsCompressedTarName(archivePath);

                if (!needsReader)
                {
                    var entry = FindUniqueEntry(archive, entryKey, ct);

                    if (entry is null)
                    {
                        // 包能打开但没有这个条目 —— 多为列表加载后压缩包被外部改过
                        throw new ArchiveEntryNotFoundException(archivePath, entryKey);
                    }

                    ValidateEntry(destDir ?? Environment.CurrentDirectory, entry);
                    if (archive.Type == ArchiveType.Zip && entry.IsEncrypted)
                        ZipAuthenticationValidator.Validate(archivePath, password, ct);
                    var previous = _approved?.Find(destFilePath);
                    ArchiveEntryWriter.Write(entry, entry.OpenEntryStream, destFilePath, ct,
                        archive.Type == ArchiveType.Zip,
                        _overwriteExisting && (_approved is null || previous.HasValue), previous);
                    return;
                }
            }
        }
        catch (InvalidOperationException ex) when (IsUnknownFormatError(ex))
        {
            // 随机访问 API 打不开（.tar.bz2 / .tar.xz / 纯 bz2 等）→ 交给流式 API
        }
        catch (InvalidFormatException ex) when (string.Equals(ex.Message, "bad password", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArchiveEncryptedException(archivePath, ex);
        }
        catch (InvalidFormatException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (IncompleteArchiveException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            throw new ArchiveEncryptedException(archivePath, ex);
        }
        catch (Exception ex) when (ex is IOException or System.IO.InvalidDataException)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }

        // 兜底：SharpCompress 其余 ArchiveException（截断/损坏包抛的
        // ArchiveException 不继承自上面任何一个，漏掉就会把英文异常抛给用户）。
        // 子类必须排在父类前，所以这条放最后。
        catch (ArchiveException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (SharpCompressException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }

        ExtractEntryWithReader(archivePath, entryKey, destFilePath, ct, password);
    }

    internal static IArchiveEntry? FindUniqueEntry(IArchive archive, string key, CancellationToken token)
    {
        var plan = new ArchiveExtractionPlan([key]);
        IArchiveEntry? selected = null;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            plan.Observe(entry.Key, entry.IsDirectory);
            if (!entry.IsDirectory && entry.Key == key) selected = entry;
        }
        return selected;
    }

    /// <summary>先排除同名歧义，再顺序解压单个条目。</summary>
    private void ExtractEntryWithReader(
        string archivePath, string entryKey, string destFilePath, CancellationToken ct, string? password)
    {
        try
        {
            using var lease = ArchiveInput.OpenRead(archivePath);
            var destination = Path.GetDirectoryName(Path.GetFullPath(destFilePath))!;
            var plan = InspectReader(archivePath, password, destination, ct, [entryKey], matchDestinations: false);
            if (plan.FileCount == 0) throw new ArchiveEntryNotFoundException(archivePath, entryKey);
            using var logical = OpenLogicalReader(archivePath, password, ct);
            var reader = logical.Reader;

            while (reader.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();

                if (!plan.BeginFile(reader.Entry)) continue;
                ValidateEntry(destination, reader.Entry);
                var previous = _approved?.Find(destFilePath);
                ArchiveEntryWriter.Write(reader.Entry, reader.OpenEntryStream, destFilePath, ct,
                    ArchiveFormatDetector.Detect(archivePath) == ArchiveFormat.Zip,
                    _overwriteExisting && (_approved is null || previous.HasValue), previous);
                return;
            }

            throw new InvalidDataException("归档读取提前结束，未读取到预检时选中的条目。");
        }
        catch (InvalidOperationException ex) when (IsUnknownFormatError(ex))
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (InvalidFormatException ex) when (string.Equals(ex.Message, "bad password", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArchiveEncryptedException(archivePath, ex);
        }
        catch (InvalidFormatException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (IncompleteArchiveException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            throw new ArchiveEncryptedException(archivePath, ex);
        }
        catch (Exception ex) when (ex is IOException or System.IO.InvalidDataException)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }

        // 兜底：SharpCompress 其余 ArchiveException（截断/损坏包抛的
        // ArchiveException 不继承自上面任何一个，漏掉就会把英文异常抛给用户）。
        // 子类必须排在父类前，所以这条放最后。
        catch (ArchiveException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
        catch (SharpCompressException ex)
        {
            throw new CorruptedArchiveException(archivePath, ex);
        }
    }

    private static IReadOnlyList<ArchiveEntryInfo> ListEntriesWithReader(string path, string? password)
    {
        try
        {
            using var logical = OpenLogicalReader(path, password);
            var reader = logical.Reader;

            return ReadFileList(Items());

            IEnumerable<IEntry> Items()
            {
                while (reader.MoveToNextEntry()) yield return reader.Entry;
            }
        }
        catch (InvalidOperationException ex) when (IsUnknownFormatError(ex))
        {
            // ─────────────────────────────────────────────────────────
            // 「内容识别不出来」在这里**不代表格式不受支持**。
            //
            // 能走到这一行，说明扩展名已经通过了受支持列表的检查
            // （真正不支持的扩展名在 Detect() 里就抛了）。
            // 所以此刻的含义是：**扩展名说是压缩包，内容却不是** ——
            // 典型是空文件、下载中断的残缺文件、扩展名被改过的文件。
            //
            // 早先这里抛 UnsupportedFormatException，用户拿着一个 .zip
            // 被告知"不支持的压缩包格式"，只会去换个软件；
            // 说成"不是有效的压缩包或已损坏"，他才会想到重新下载。
            // ─────────────────────────────────────────────────────────
            throw new CorruptedArchiveException(path, ex);
        }
        catch (InvalidFormatException ex) when (string.Equals(ex.Message, "bad password", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArchiveEncryptedException(path, ex);
        }
        catch (InvalidFormatException ex)
        {
            throw new CorruptedArchiveException(path, ex);
        }
        catch (Exception ex) when (ex is IOException or System.IO.InvalidDataException)
        {
            throw new CorruptedArchiveException(path, ex);
        }
        catch (ArchiveException ex)
        {
            // 同 OpenArchive：子类在前，父类兜底在最后
            throw new CorruptedArchiveException(path, ex);
        }
        catch (SharpCompressException ex)
        {
            throw new CorruptedArchiveException(path, ex);
        }
    }

    private static void ValidateEntry(string destDir, IEntry entry)
    {
        ArchivePathGuard.Validate(destDir, entry.Key, entry.LinkTarget);
        ArchiveExpansionBudget.Current?.CheckDeclared(entry.Size);
    }

    private static IReadOnlyList<ArchiveEntryInfo> ReadFileList(IEnumerable<IEntry> entries)
    {
        var items = new List<ArchiveEntryInfo>();
        var token = ArchiveReadLimits.Token;
        var budget = ArchiveExpansionBudget.Current;
        long declared = 0;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.IsDirectory) continue;
            if (entry.Size > 0)
            {
                if (entry.Size > long.MaxValue - declared) throw new IOException("归档声明的解压总大小溢出。");
                declared += entry.Size;
                budget?.CheckDeclared(declared);
            }
            items.Add(ToEntryInfo(entry));
        }
        token.ThrowIfCancellationRequested();
        return items;
    }

    private static ArchiveEntryInfo ToEntryInfo(IEntry entry) => new(
        FileName: entry.Key ?? string.Empty,
        Size: entry.Size,
        CompressedSize: entry.CompressedSize,
        ModifiedTime: entry.LastModifiedTime,
        // zip 的中央目录不加密，所以加密包也能列出条目 —— 只有解压时才需要密码。
        // 把标志带上，界面就能在用户点解压之前提示"需要密码"。
        IsEncrypted: HasEncryptedPayload(entry));

    // SharpCompress 0.48 reports a missing 7z data stream as encrypted.
    // Keep opening the stream normally, including for zero-length entries.
    // Encrypted headers are handled by the decoder before entries exist.
    internal static bool HasEncryptedPayload(IEntry entry) =>
        entry is not SharpCompress.Archives.SevenZip.SevenZipArchiveEntry { Size: 0, CompressedSize: 0 }
        && entry.IsEncrypted;

    // Pure BZ2/XZ streams have already been handled by StandaloneCompressedFile before these calls.
    internal static bool UseTarReader(string path)
        => StandaloneCompressedFile.IsCompressedTarName(path) || ArchiveFormatDetector.Detect(path) is ArchiveFormat.Tar or ArchiveFormat.BZip2 or ArchiveFormat.Xz;

    internal static LogicalReader OpenLogicalReader(string path, string? password, CancellationToken token = default)
        => new(path, password, token);

    private ArchiveExtractionPlan InspectReader(string path, string? password, string destination,
        CancellationToken token, HashSet<string>? wanted, bool matchDestinations = true)
    {
        using var logical = OpenLogicalReader(path, password, token);
        var plan = ArchiveExtractionPlan.Inspect(destination, ReadEntries(), wanted, token, _overwriteExisting, matchDestinations, _approved);
        logical.Complete(token);
        return plan;

        IEnumerable<IEntry> ReadEntries()
        {
            while (logical.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();
                yield return logical.Entry;
            }
        }
    }

    internal sealed class LogicalReader : IDisposable
    {
        private readonly Stream _source;
        private readonly Stream? _decoded;
        private readonly Stream? _tarInput;
        private readonly IReader? _archiveReader;
        private readonly System.Formats.Tar.TarReader? _tarReader;
        private readonly ReaderOptions _options;
        private System.Formats.Tar.TarEntry? _tarEntry;

        public LogicalReader Reader => this;
        public IEntry Entry => _archiveReader?.Entry ?? new TarEntryInfo(
            _tarEntry ?? throw new InvalidOperationException("No current TAR entry."), _options);
        public bool MoveToNextEntry()
        {
            ArchiveReadLimits.Token.ThrowIfCancellationRequested();
            if (_archiveReader is not null) return _archiveReader.MoveToNextEntry();
            do
            {
                // .NET 8's non-seekable cursor skips padding without consuming a sole
                // remaining data byte. Consume that byte before asking it to advance.
                if (_tarEntry?.DataStream is { CanSeek: false } data &&
                    _tarEntry.Length > 0 && data.Position == _tarEntry.Length - 1 && data.ReadByte() < 0)
                    throw new InvalidDataException("TAR 条目数据被截断。");
                _tarEntry = _tarReader!.GetNextEntry(copyData: false);
                if (_tarEntry is System.Formats.Tar.PaxTarEntry pax && ContainsSparseMetadata(pax.ExtendedAttributes) ||
                    _tarEntry is System.Formats.Tar.PaxGlobalExtendedAttributesTarEntry global && ContainsSparseMetadata(global.GlobalExtendedAttributes))
                    throw new InvalidDataException("暂不支持此 TAR 稀疏文件元数据，已停止解压。");
                if (_tarEntry is System.Formats.Tar.PaxGlobalExtendedAttributesTarEntry defaults &&
                    defaults.GlobalExtendedAttributes.Keys.Any(static key => key is "path" or "linkpath" or "size" or "mtime" or "hdrcharset"))
                    throw new InvalidDataException("暂不支持此 TAR 全局条目属性，已停止解压。");
                // A global header is metadata, not a filesystem entry. Never validate or
                // write its implementation-generated name as though it were user content.
            } while (_tarEntry is System.Formats.Tar.PaxGlobalExtendedAttributesTarEntry);
            return _tarEntry is not null;
        }
        private static bool ContainsSparseMetadata(IReadOnlyDictionary<string, string> attributes)
            => attributes.Keys.Any(key => key == "GNU.sparse" || key.StartsWith("GNU.sparse.", StringComparison.Ordinal) ||
                key is "SCHILY.realsize" or "SUN.holesdata" || key == "SCHILY.filetype" && attributes[key] == "sparse");
        public Stream OpenEntryStream() => _archiveReader is not null
            ? _archiveReader.OpenEntryStream() : new BorrowedTarStream(_tarEntry?.DataStream ?? Stream.Null);

        // TarReader owns its substream and needs its position when advancing. The entry
        // writer owns only this view; disposal must not invalidate TarReader's cursor.
        private sealed class BorrowedTarStream(Stream input) : Stream
        {
            public override bool CanRead => input.CanRead;
            public override bool CanSeek => input.CanSeek;
            public override bool CanWrite => false;
            public override long Length => input.Length;
            public override long Position { get => input.Position; set => input.Position = value; }
            public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
            public override int Read(Span<byte> buffer) => input.Read(buffer);
            public override long Seek(long offset, SeekOrigin origin) => input.Seek(offset, origin);
            public override void Flush() => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        public double SourceProgress => Math.Min(99, 99.0 * _source.Position / Math.Max(1.0, _source.Length));

        public LogicalReader(string path, string? password, CancellationToken token)
        {
            _source = ArchiveInput.OpenRead(path);
            try
            {
                _options = ArchiveTextEncoding.CreateReaderOptions(password);
                var format = ArchiveFormatDetector.Detect(path);
                if (format == ArchiveFormat.Tar)
                {
                    // Probe seekable headers, not bodies. Keep the existing legacy-name
                    // codec for non-PAX TAR (including GBK/V7/GNU names).
                    bool hasPax = false;
                    using (var validation = new TarMetadataValidationStream(_source))
                    using (var probe = new System.Formats.Tar.TarReader(validation, leaveOpen: true))
                    {
                        while (probe.GetNextEntry(copyData: false) is { } entry)
                        {
                            token.ThrowIfCancellationRequested();
                            ArchiveReadLimits.Token.ThrowIfCancellationRequested();
                            if (entry.Format == System.Formats.Tar.TarEntryFormat.Pax) { hasPax = true; break; }
                        }
                    }
                    _source.Position = 0;
                    if (hasPax)
                    {
                        _tarInput = new TarMetadataValidationStream(_source);
                        _tarReader = new System.Formats.Tar.TarReader(_tarInput, leaveOpen: true);
                    }
                    else _archiveReader = ReaderFactory.OpenReader(_source, _options);
                }
                else if (StandaloneCompressedFile.IsCompressedTarName(path) || format is ArchiveFormat.BZip2 or ArchiveFormat.Xz)
                {
                    // Detect once using the existing magic-number policy. Probe the decoded
                    // TAR header instead of rewinding a potentially >900KB compressed block.
                    // Include metadata, padding and unselected entries in the decoding
                    // budget even when the operation never writes those bytes.
                    var budget = ArchiveExpansionBudget.ForLength(_source.Length);
                    Stream decoder = format switch
                    {
                        ArchiveFormat.GZip => new System.IO.Compression.GZipStream(_source,
                            System.IO.Compression.CompressionMode.Decompress, leaveOpen: true),
                        ArchiveFormat.BZip2 => SharpCompress.Providers.CompressionProviderRegistry.Default
                            .CreateDecompressStream(CompressionType.BZip2, _source),
                        ArchiveFormat.Xz => SharpCompress.Providers.CompressionProviderRegistry.Default
                            .CreateDecompressStream(CompressionType.Xz, _source),
                        _ => throw new InvalidFormatException("压缩 TAR 的外层格式无效。")
                    };
                    _decoded = new ArchiveReadStream(decoder, token, budget.CheckDecodedLength);
                    var prefix = new byte[512];
                    var count = 0;
                    while (count < prefix.Length)
                    {
                        var received = _decoded.Read(prefix, count, prefix.Length - count);
                        if (received == 0) break;
                        count += received;
                    }
                    var replay = new PrefixReadStream(prefix, count, _decoded);
                    if (count >= 262 && prefix.AsSpan(257, 5).SequenceEqual("ustar"u8))
                    {
                        // The framework reader consumes PAX metadata instead of exposing it as files.
                        _tarInput = new TarMetadataValidationStream(replay);
                        _tarReader = new System.Formats.Tar.TarReader(_tarInput, leaveOpen: true);
                    }
                    else
                    {
                        // Preserve V7's existing cursor semantics (notably one-byte files).
                        var recorded = SharpCompress.IO.SharpCompressStream.Create(replay, 900_000);
                        _tarInput = recorded;
                        recorded.StartRecording();
                        _archiveReader = SharpCompress.Readers.Tar.TarReader.OpenReader(recorded, _options);
                    }
                }
                else _archiveReader = ReaderFactory.OpenReader(_source, _options);
            }
            catch
            {
                _tarReader?.Dispose();
                _tarInput?.Dispose();
                _decoded?.Dispose();
                _source.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            try { _archiveReader?.Dispose(); _tarReader?.Dispose(); }
            finally
            {
                try { _tarInput?.Dispose(); }
                finally { try { _decoded?.Dispose(); } finally { _source.Dispose(); } }
            }
        }

        public void Complete(CancellationToken token)
        {
            if (_decoded is null) return;
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(256 * 1024);
            try
            {
                while (_decoded.Read(buffer, 0, buffer.Length) != 0)
                    token.ThrowIfCancellationRequested();
                token.ThrowIfCancellationRequested();
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
        }
    }

    private static bool IsUnknownFormatError(Exception ex)
        => ex.Message.Contains(UnknownFormatMessage, StringComparison.Ordinal);

    private static void ThrowIfFileMissing(string path)
    {
        if (!File.Exists(path))
        {
            throw new ArchiveFileNotFoundException(path);
        }
    }
}
