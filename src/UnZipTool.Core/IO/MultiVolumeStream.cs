using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnZipTool.Core.Exceptions;

namespace UnZipTool.Core.IO;

/// <summary>
/// 把一组「分卷文件」当成**一个可随机访问的流**来用。
///
/// 按编号读取 .001、.002 等连续的字节片段，无需在磁盘上生成合并副本。
/// ZIP 中央目录位于文件尾部，因此保留跨卷随机定位能力。
/// </summary>
public sealed class MultiVolumeStream : Stream
{
    /// <summary>卷号后缀：<c>.001</c>、<c>.002</c>……（至少 3 位，超过 999 自然变 4 位）。</summary>
    private static readonly Regex VolumeSuffix =
        new(@"^(?<stem>.+)\.(?<number>\d{3,})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly FileStream[] _streams;

    /// <summary>每一卷在整个逻辑流里的起始偏移。</summary>
    private readonly long[] _starts;

    private long _position;

    private MultiVolumeStream(IReadOnlyList<string> volumePaths)
    {
        VolumePaths = volumePaths;

        _streams = new FileStream[volumePaths.Count];
        _starts = new long[volumePaths.Count];

        long offset = 0;
        try
        {
            for (var i = 0; i < volumePaths.Count; i++)
            {
                _starts[i] = offset;
                _streams[i] = File.OpenRead(volumePaths[i]);
                offset = checked(offset + _streams[i].Length);
            }
        }
        catch
        {
            // A later volume can be locked even when all names were present.
            foreach (var stream in _streams) stream?.Dispose();
            throw;
        }

        Length = offset;
    }

    /// <summary>实际打开的卷文件（按顺序）。</summary>
    public IReadOnlyList<string> VolumePaths { get; }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => true;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length { get; }

    /// <inheritdoc />
    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    /// <summary>
    /// 判断一个路径是否是分卷的**第一卷**（形如 <c>xxx.zip.001</c>）。
    ///
    /// 其他卷也可以打开，读取时统一从第一卷开始并检查连续性。
    /// </summary>
    public static bool IsFirstVolume(string path)
    {
        var name = Path.GetFileName(path);
        var match = VolumeSuffix.Match(name);
        return match.Success && match.Groups["number"].Value == "001";
    }

    /// <summary>判断是否是任意一卷（含 <c>.002</c> 等）。</summary>
    public static bool IsVolumePart(string path) => VolumeSuffix.IsMatch(Path.GetFileName(path));

    /// <summary>
    /// 去掉卷号，返回"逻辑文件名"。
    ///
    /// <c>备份.tar.gz.001</c> → <c>备份.tar.gz</c>；非分卷则原样返回文件名。
    ///
    /// 用途：所有**按扩展名判断**的地方都必须先经过它。
    /// 否则 <c>.tar.gz.001</c> 的扩展名是 <c>.001</c>，
    /// "是不是 tar.gz"这类判断会全部落空 —— 实测后果是
    /// 分卷的 tar.gz 打不开（走错了解压分支）。
    /// </summary>
    public static string GetLogicalName(string path)
    {
        var name = Path.GetFileName(path);
        var match = VolumeSuffix.Match(name);
        return match.Success ? match.Groups["stem"].Value : name;
    }

    /// <summary>
    /// 从第一卷出发，按卷号顺序找出**连续**的全部卷。
    ///
    /// 遇到缺号立即抛异常而不是"能读到哪算哪"：分卷包缺一卷就是彻底损坏，
    /// 硬读下去只会得到一个解到一半的目录，让用户以为文件本来就少。
    /// </summary>
    /// <param name="firstVolumePath">第一卷路径（<c>xxx.zip.001</c>）。</param>
    /// <exception cref="ArchiveServiceException">缺少第一卷，或卷号不连续。</exception>
    public static IReadOnlyList<string> DiscoverVolumes(string firstVolumePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(firstVolumePath);

        var full = Path.GetFullPath(firstVolumePath);
        var match = VolumeSuffix.Match(Path.GetFileName(full));

        if (!match.Success)
        {
            throw new ArchiveServiceException($"{Path.GetFileName(full)} 不是分卷文件（应为 xxx.zip.001 这种形式）。");
        }

        var stem = match.Groups["stem"].Value;
        var directory = Path.GetDirectoryName(full) ?? string.Empty;

        var paths = new List<string>();
        for (var number = 1; ; number++)
        {
            var candidate = Path.Combine(
                directory,
                stem + "." + number.ToString("D3", CultureInfo.InvariantCulture));

            if (!File.Exists(candidate))
            {
                if (number == 1)
                {
                    throw new ArchiveServiceException(
                        $"找不到分卷的第一卷：{Path.GetFileName(candidate)}。请确认分卷文件齐全。");
                }

                // 本卷不存在 → 如果后面还有卷，说明中间缺号
                if (Directory.EnumerateFiles(directory, stem + ".*")
                    .Any(p => VolumeSuffix.Match(Path.GetFileName(p)) is { Success: true } later
                        && string.Equals(later.Groups["stem"].Value, stem, StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(later.Groups["number"].Value, out var n) && n > number))
                {
                    throw new ArchiveServiceException(
                        $"分卷不完整：缺少 {Path.GetFileName(candidate)}。请把全部卷放在同一个文件夹里。");
                }

                break;
            }

            paths.Add(candidate);
        }

        return paths;
    }

    /// <summary>打开一个分卷包（传入第一卷路径）。</summary>
    /// <exception cref="ArchiveServiceException">分卷缺失或不完整。</exception>
    public static MultiVolumeStream Open(string firstVolumePath)
        => new(DiscoverVolumes(firstVolumePath));

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        if (_position >= Length || buffer.Length == 0)
        {
            return 0;
        }

        var index = LocateIndex(_position);
        var stream = _streams[index];
        stream.Position = _position - _starts[index];

        // 一次 Read 不跨越卷边界：跨卷读取会让调用方拿到"两卷拼起来"的数据，
        // 虽然字节上没错，但边界处一旦出错极难定位。多一次调用换来可排查性。
        var available = (int)Math.Min(buffer.Length, _starts[index] + stream.Length - _position);
        var read = stream.Read(buffer[..available]);

        _position += read;
        return read;
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };

        _position = Math.Clamp(target, 0, Length);
        return _position;
    }

    /// <inheritdoc />
    public override void Flush()
    {
        // 只读流，无需刷新
    }

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException("分卷流是只读的。");

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
        => throw new NotSupportedException("分卷流是只读的。");

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var stream in _streams)
            {
                stream.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>二分查出某个全局偏移落在第几卷。卷数通常只有几个到几十个。</summary>
    private int LocateIndex(long position)
    {
        var low = 0;
        var high = _starts.Length - 1;

        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (position >= _starts[mid])
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        return low;
    }
}
