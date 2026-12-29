using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace UnZipTool.Core.IO;

/// <summary>
/// 边写边切分卷的输出流。
///
/// 写入 <c>备份.zip</c> 时产生 <c>备份.zip.001</c>、<c>备份.zip.002</c>……
/// 每卷最多 <see cref="MaxVolumeBytes"/> 字节（最后一卷可能不足）。
///
/// 这些分卷是输出字节流的连续片段，合并后恢复为单个归档。
/// 它们不采用 PKZIP 跨卷格式（x.z01），也不创建 RAR 文件。
///
/// 写入时每卷使用独占的新文件。提交先把同名旧分卷改成备份名，
/// 再从末卷到首卷发布新文件。中途失败时恢复旧卷，保留其他程序的 .part 文件。
/// 多次改名不能保证断电原子性，无法恢复的备份会保留并报告。
/// </summary>
public sealed class SplittingStream : Stream
{
    /// <summary>单卷最小体积。再小就只是徒增卷数，没有实际意义。</summary>
    public const long MinimumVolumeBytes = 16 * 1024;

    private readonly string _basePath;
    private readonly string _directory;
    private readonly string _transactionId = Guid.NewGuid().ToString("N");
    private readonly List<ArchiveOutputTarget> _previous;
    private readonly List<string> _volumePaths = [];
    private readonly Dictionary<string, string> _pending = new(StringComparer.Ordinal);

    private FileStream? _current;
    private long _currentSize;
    private bool _committed;
    private bool _disposed;

    /// <summary>创建分卷输出流。</summary>
    /// <param name="basePath">基础路径，即"不分卷时压缩包该叫什么"，如 <c>D:\备份.zip</c>。</param>
    /// <param name="maxVolumeBytes">每卷最大字节数。</param>
    public SplittingStream(string basePath, long maxVolumeBytes, OutputApproval? approval = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);

        if (maxVolumeBytes < MinimumVolumeBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxVolumeBytes),
                maxVolumeBytes,
                $"单卷体积不能小于 {MinimumVolumeBytes / 1024} KB。");
        }

        _basePath = Path.GetFullPath(basePath);
        MaxVolumeBytes = maxVolumeBytes;

        ArchivePathGuard.ValidateFile(_basePath);
        _directory = Path.GetDirectoryName(_basePath)!;
        Directory.CreateDirectory(_directory);
        _previous = ExistingVolumes();
        approval?.VerifyVolumes(_previous);
    }

    /// <summary>每卷最大字节数。</summary>
    public long MaxVolumeBytes { get; }

    /// <summary>本次写入产生的卷（临时名，<c>Commit</c> 后变为最终名）。</summary>
    public IReadOnlyList<string> VolumePaths => _volumePaths;

    /// <summary>已写入的总字节数。</summary>
    public long TotalBytes { get; private set; }

    /// <summary>卷数。</summary>
    public int VolumeCount => _volumePaths.Count;

    /// <summary>某个卷号的最终文件名（001 起）。</summary>
    public string FinalPathOf(int oneBasedIndex)
        => _basePath + "." + oneBasedIndex.ToString("D3", CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override bool CanRead => false;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => !_disposed && !_committed;

    /// <inheritdoc />
    public override long Length => TotalBytes;

    /// <inheritdoc />
    public override long Position
    {
        get => TotalBytes;
        set => throw new NotSupportedException("分卷输出流是只进的，不支持定位。");
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
        => Write(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_committed) throw new InvalidOperationException("分卷已提交。");
        while (!buffer.IsEmpty)
        {
            EnsureCurrentVolume();

            var remaining = MaxVolumeBytes - _currentSize;
            var take = (int)Math.Min(buffer.Length, remaining);

            _current!.Write(buffer[..take]);
            _currentSize += take;
            TotalBytes += take;
            buffer = buffer[take..];

            // 写满一卷就在下一次循环开头轮转；最后正好写满时不预先建空卷，
            // 否则会多出一个 0 字节的尾卷（7-Zip 不会这样，用户看到会困惑）
            if (_currentSize >= MaxVolumeBytes)
            {
                CloseCurrentVolume();
            }
        }
    }

    /// <inheritdoc />
    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _current?.Flush();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
        => throw new NotSupportedException("分卷输出流是只写的。");

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
        => throw new NotSupportedException("分卷输出流是只进的，不支持定位。");

    /// <inheritdoc />
    public override void SetLength(long value)
        => throw new NotSupportedException("分卷输出流不支持改变长度。");

    /// <summary>Publish all completed volumes as a set, rolling back on failure.</summary>
    public void Commit() => Commit(CancellationToken.None);

    public void Commit(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_committed) throw new InvalidOperationException("分卷已提交。");
        token.ThrowIfCancellationRequested();
        if (_volumePaths.Count == 0) EnsureCurrentVolume();
        CloseCurrentVolume();

        // Exclude simultaneous publication of this archive by another FileBox process.
        var fileName = Path.GetFileName(_basePath).ToUpperInvariant();
        var key = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fileName));
        var lockPath = Path.Combine(_directory, $".filebox-{Convert.ToHexString(key)}.lock");
        ArchivePathGuard.ValidateRoot(_directory);
        using var writeLock = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        if (!_previous.SequenceEqual(ExistingVolumes(token)))
            throw new IOException("分卷在压缩期间发生变化，未覆盖现有文件。");

        // Check the entire set before renaming even the first old volume. A content
        // hash can verify a read, but cannot identify a replacement during rollback.
        foreach (var pending in _volumePaths)
        {
            token.ThrowIfCancellationRequested();
            ArchivePathGuard.ValidateFile(pending);
            if (!_pending.TryGetValue(pending, out var expected) || FileIdentity.Read(pending, token) != expected)
                throw new IOException($"临时分卷已改变，未覆盖现有文件：{pending}");
        }
        if (_previous.Count != 0 && (!StagedFiles.CanTrackDirectory(_directory)
            || _previous.Any(volume => volume.Identity?.Contains(':') != true)
            || _pending.Values.Any(identity => !identity.Contains(':'))))
            throw new IOException("当前文件系统无法可靠跟踪分卷，已保留旧卷。请使用新的文件名。");

        var backups = new List<(string Original, string Copy, string Identity)>();
        var published = new StagedFiles(token);
        var newIdentities = new string[_volumePaths.Count];
        try
        {
            for (int i = 0; i < _previous.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                string original = _previous[i].Path;
                if (ArchiveOutputTarget.Capture(original, token: token) != _previous[i])
                    throw new IOException("分卷在替换前发生变化，已停止提交。");
                string copy = Path.Combine(_directory, $".filebox-{_transactionId}-{i + 1:D3}.bak");
                var identity = new StagedFiles(token).MoveFile(original, copy, _previous[i].Identity!);
                backups.Add((original, copy, identity));
            }

            // The first volume only appears once all of its companions are in place.
            for (int i = _volumePaths.Count - 1; i >= 0; i--)
            {
                token.ThrowIfCancellationRequested();
                var final = FinalPathOf(i + 1);
                string pending = _volumePaths[i];
                newIdentities[i] = published.MoveFile(pending, final, _pending[pending]);
                _pending.Remove(pending);
            }

            token.ThrowIfCancellationRequested();
            if (!ExistingVolumes(token).Select(v => v.Identity).SequenceEqual(newIdentities))
                throw new IOException("分卷在提交时发生变化，已停止。");
        }
        catch (Exception failure)
        {
            List<Exception> errors = [failure];
            // A visible volume may already have been replaced by a different writer.
            // Never move an unverified file back into temporary storage for deletion.
            try { published.RollBack(); }
            catch (IOException error) { errors.Add(error); }
            for (int i = backups.Count - 1; i >= 0; i--)
            {
                var (original, copy, identity) = backups[i];
                try { new StagedFiles().MoveFile(copy, original, identity); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    errors.Add(error);
                }
            }
            var pattern = $".filebox-{_transactionId}-*.bak";
            if (errors.Count > 1 || Directory.EnumerateFiles(_directory, pattern).Any())
                throw new IOException($"分卷未全部恢复。已保留有冲突的文件，请检查输出目录和 {pattern} 备份。",
                    new AggregateException(errors));
            throw;
        }

        _committed = true;
        for (int i = 0; i < _volumePaths.Count; i++) _volumePaths[i] = FinalPathOf(i + 1);
        List<Exception> retained = [];
        foreach (var (_, copy, identity) in backups)
        {
            try { StagedFiles.RemoveUnchangedFile(copy, identity); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                retained.Add(error);
            }
        }
        if (retained.Count != 0)
            throw new IOException($"新分卷已提交，有 {retained.Count} 个旧备份无法安全清理。请检查 .filebox-{_transactionId}-*.bak。",
                new AggregateException(retained));
    }

    /// <summary>放弃写入，仅移除本次创建且未改变的临时分卷。</summary>
    public void Discard()
    {
        if (_committed) return;
        CloseCurrentVolume();
        foreach (var (path, identity) in _pending)
        {
            try { StagedFiles.RemoveUnchangedFile(path, identity); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Leave foreign or locked files untouched without masking the original failure.
            }
        }
        _pending.Clear();
        _volumePaths.Clear();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try { CloseCurrentVolume(); }
            finally { if (!_committed) Discard(); }
        }

        base.Dispose(disposing);
    }

    // ───────────────────────────── 内部 ─────────────────────────────

    private void EnsureCurrentVolume()
    {
        if (_current is not null)
        {
            return;
        }

        ArchivePathGuard.ValidateRoot(_directory);
        var path = Path.Combine(_directory, $".filebox-{_transactionId}-{_volumePaths.Count + 1:D3}.part");
        _current = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        _volumePaths.Add(path);
        _currentSize = 0;
    }

    private void CloseCurrentVolume()
    {
        if (_current is null)
        {
            return;
        }

        var stream = _current;
        _current = null;
        _pending.Add(stream.Name, FileIdentity.CloseAndCapture(stream));
    }

    private List<ArchiveOutputTarget> ExistingVolumes(CancellationToken token = default)
    {
        string prefix = Path.GetFileName(_basePath) + ".";
        var volumes = new SortedDictionary<int, ArchiveOutputTarget>();
        foreach (var path in Directory.EnumerateFileSystemEntries(_directory, prefix + "*"))
        {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(path);
            if (!file.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var suffix = file.Name[prefix.Length..];
            if (suffix.Length < 3 || !suffix.All(char.IsAsciiDigit)) continue;
            if (!int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1 ||
                suffix != number.ToString("D3", CultureInfo.InvariantCulture) ||
                (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0 ||
                !volumes.TryAdd(number, ArchiveOutputTarget.Capture(path, token: token)))
                throw new IOException($"无法安全替换已有分卷：{file.Name}。请更换输出名称。");
        }
        if (volumes.Count == 0) return [];
        if (volumes.Keys.Last() != volumes.Count)
            throw new IOException("已有分卷编号不连续，请更换输出名称以保留原文件。");
        var result = volumes.Values.ToList();
        if (result.Count > 1)
        {
            long bytes = result[0].Length ?? 0;
            if (bytes < MinimumVolumeBytes || result.Take(result.Count - 1).Any(v => v.Length != bytes) ||
                result[^1].Length <= 0 || result[^1].Length > bytes)
                throw new IOException("已有分卷的大小不一致，请更换输出名称以保留原文件。");
        }
        return result;
    }
}
