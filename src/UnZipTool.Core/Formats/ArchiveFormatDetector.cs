using System.IO;
using SharpCompress.Archives;
using SharpCompress.Factories;
using SharpCompress.Readers;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;

namespace UnZipTool.Core.Formats;

/// <summary>受支持的压缩包格式。</summary>
public enum ArchiveFormat
{
    /// <summary>未知 / 不支持。</summary>
    Unknown,

    /// <summary>ZIP，魔数 50 4B（"PK"）。</summary>
    Zip,

    /// <summary>RAR 4.x 和 5.x 文件头。</summary>
    Rar,

    /// <summary>7-Zip，魔数 37 7A BC AF 27 1C（"7z¼¯'\x1c"）。</summary>
    SevenZip,

    /// <summary>GZip，魔数 1F 8B（含 .tar.gz / .tgz）。</summary>
    GZip,

    /// <summary>BZip2，魔数 42 5A 68（"BZh"，含 .tar.bz2 / .tbz2）。</summary>
    BZip2,

    /// <summary>XZ，魔数 FD 37 7A 58 5A 00（含 .tar.xz / .txz）。</summary>
    Xz,

    /// <summary>TAR（无固定魔数；POSIX "ustar" 签名位于 257 偏移处，可选）。</summary>
    Tar
}

/// <summary>
/// 压缩包格式探测器：扩展名 + 文件头（Magic Number）双重判断。
///
/// 判定规则：魔数优先（内容权威，可识破改扩展名的伪装文件），
/// 魔数无命中时回退扩展名（可识别无签名旧式 tar、自解压 SFX 等场景）；
/// 两者都无法识别时抛 <see cref="UnsupportedFormatException"/>。
/// </summary>
public static class ArchiveFormatDetector
{
    /// <summary>魔数表（C# 12 集合表达式初始化）。键序即匹配优先级（无前缀冲突）。</summary>
    private static readonly Dictionary<ArchiveFormat, byte[]> MagicNumbers = new()
    {
        [ArchiveFormat.Zip] = [0x50, 0x4B],                          // "PK"
        [ArchiveFormat.Rar] = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00], // "Rar!\x1a\x07\x00"
        [ArchiveFormat.SevenZip] = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C], // "7z\xbc\xaf\x27\x1c"
        [ArchiveFormat.GZip] = [0x1F, 0x8B],
        [ArchiveFormat.BZip2] = [0x42, 0x5A, 0x68],                  // "BZh"
        [ArchiveFormat.Xz] = [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00]     // "\xfd7zXZ\x00"
    };

    /// <summary>POSIX tar 在 257 偏移处的可选签名（"ustar"）。</summary>
    private static readonly byte[] UstarSignature = [0x75, 0x73, 0x74, 0x61, 0x72]; // "ustar"

    /// <summary>读取文件头所需的最大字节数（最长魔数 7 字节，tar 签名 + 5）。</summary>
    private const int MaxHeaderLength = 16;

    /// <summary>tar 的 "ustar" 签名所在偏移。</summary>
    private const int UstarOffset = 257;

    // ─────────────────────────────────────────────────────────────
    // 双重检测入口
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 检测压缩包格式：魔数优先，扩展名兜底；均无法识别时抛 <see cref="UnsupportedFormatException"/>。
    /// </summary>
    /// <param name="path">文件完整路径。</param>
    /// <exception cref="ArchiveFileNotFoundException">文件不存在。</exception>
    /// <exception cref="UnsupportedFormatException">魔数与扩展名均无法识别。</exception>
    public static ArchiveFormat Detect(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
        {
            throw new ArchiveFileNotFoundException(path);
        }

        // ① 文件头（魔数）检测：内容权威
        var format = DetectByMagicNumber(path);

        // ② 扩展名检测兜底：覆盖无 "ustar" 签名的旧式 tar、
        //    自解压（SFX）zip 等魔数不在文件头的场景
        if (format == ArchiveFormat.Unknown)
        {
            format = DetectByExtension(path);
        }

        // ③ 双重检测均失败 → 自定义异常
        if (format == ArchiveFormat.Unknown)
        {
            throw new UnsupportedFormatException(path);
        }

        // ④ 分卷包：确认卷齐全（详见 EnsureVolumesComplete 的注释）
        EnsureVolumesComplete(path);
        return format;
    }

    /// <summary>
    /// 分卷包：确认卷是齐全的。
    ///
    /// 为什么放在 <see cref="Detect"/> 里：所有读取入口（列表、解压、单条提取、
    /// 选择性解压）都以它开头，放在这里才不会漏掉某一处。
    ///
    /// 为什么必须提前查：SharpCompress 自己的多卷探测遇到缺卷会**静默截断**，
    /// 直到解压器找不到中央目录才报错，文案是"文件已损坏"——
    /// 与真正的原因（少了一卷）不符，会把用户引向"重新下载整个包"这条错路。
    /// </summary>
    private static void EnsureVolumesComplete(string path)
    {
        if (MultiVolumeStream.IsVolumePart(path))
        {
            MultiVolumeStream.DiscoverVolumes(path);
        }
    }

    /// <summary>仅按文件头（魔数）检测；无法识别返回 <see cref="ArchiveFormat.Unknown"/>，不抛异常。</summary>
    /// <param name="path">文件完整路径。</param>
    public static ArchiveFormat DetectByMagicNumber(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = File.OpenRead(path);
        return DetectByMagicNumber(stream);
    }

    /// <summary>仅按文件头（魔数）检测流格式；无法识别返回 <see cref="ArchiveFormat.Unknown"/>。</summary>
    /// <param name="stream">可读取的流（从当前位置探测，探测后位置不保证还原）。</param>
    public static ArchiveFormat DetectByMagicNumber(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = new byte[MaxHeaderLength];
        var read = Fill(stream, header);

        // The RAR 5 signature adds a version byte before the terminating zero.
        if (header.AsSpan(0, read).StartsWith("Rar!\x1a\x07\x01\x00"u8)) return ArchiveFormat.Rar;

        // 命中已知魔数？
        foreach (var (format, magic) in MagicNumbers)
        {
            if (StartsWith(header.AsSpan(0, read), magic))
            {
                return format;
            }
        }

        // tar：POSIX "ustar" 签名位于 257 偏移（可选，无签名则无法由魔数判定）
        if (read == MaxHeaderLength)
        {
            stream.Position = UstarOffset;
            var ustar = new byte[UstarSignature.Length];
            if (Fill(stream, ustar) == UstarSignature.Length
                && ustar.AsSpan().SequenceEqual(UstarSignature))
            {
                return ArchiveFormat.Tar;
            }
        }

        return ArchiveFormat.Unknown;
    }

    /// <summary>仅按扩展名检测；无法识别返回 <see cref="ArchiveFormat.Unknown"/>，不抛异常、不访问磁盘。</summary>
    /// <param name="path">文件路径（只取文件名）。</param>
    public static ArchiveFormat DetectByExtension(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // 分卷包：x.zip.001 的扩展名是 .001，本身不表达格式，
        // 必须先把卷号剥掉、按主干（x.zip → .zip）判断。
        // tar 这类没有可靠魔数的格式尤其依赖这条兜底。
        if (MultiVolumeStream.IsVolumePart(path))
        {
            var lastDot = path.LastIndexOf('.');
            if (lastDot > 0)
            {
                return DetectByExtension(path[..lastDot]);
            }
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".zip" or ".zipx" or ".cbz" => ArchiveFormat.Zip,
            ".rar" or ".cbr" => ArchiveFormat.Rar,
            ".7z" => ArchiveFormat.SevenZip,
            ".tar" => ArchiveFormat.Tar,
            ".gz" or ".tgz" or ".taz" => ArchiveFormat.GZip,
            ".bz2" or ".tbz" or ".tbz2" or ".tb2" or ".tz2" => ArchiveFormat.BZip2,
            ".xz" or ".txz" => ArchiveFormat.Xz,
            _ => ArchiveFormat.Unknown
        };
    }

    /// <summary>是否为受支持的扩展名（服务层预判入口，不访问磁盘）。</summary>
    public static bool IsSupportedExtension(string path)
        => DetectByExtension(path) != ArchiveFormat.Unknown;

    // ─────────────────────────────────────────────────────────────
    // Reader / Archive 选择（switch 表达式 → 对应 SharpCompress 实现）
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 根据格式创建对应的 SharpCompress 流式 <see cref="IReader"/>。
    ///
    /// 格式对应关系（根据 SharpCompress 的格式识别及本项目测试核实）：
    /// - Zip / Rar / Tar：各格式工厂显式实现 IReaderFactory；
    /// - GZip / BZip2 / Xz：可能包着内层 tar（.tar.gz / .tar.bz2 / .tar.xz），
    ///   统一走 <see cref="ReaderFactory.Open"/>——其工厂链
    ///   （GZipFactory / TarFactory 的 TryOpenReader）会自动解开“压缩层 + tar”两层；
    /// - 7z：SharpCompress 未提供流式 Reader（SevenZipFactory 未实现 IReaderFactory，
    ///   7z 必须随机访问），请改用 <see cref="OpenArchive"/>。
    /// </summary>
    /// <param name="format">目标格式（来自 <see cref="Detect"/>）。</param>
    /// <param name="stream">压缩包流（调用方负责生命周期）。</param>
    /// <param name="options">读取选项，默认 null 时使用默认选项。</param>
    public static IReader OpenReader(ArchiveFormat format, Stream stream, ReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= new ReaderOptions();

        return format switch
        {
            ArchiveFormat.Zip => new ZipFactory().OpenReader(stream, options),
            ArchiveFormat.Rar => new RarFactory().OpenReader(stream, options),
            ArchiveFormat.Tar => new TarFactory().OpenReader(stream, options),

            // 压缩 tar 组合格式：工厂链自动解包（GZipFactory.TryOpenReader 检查 gzip 内是否为 tar；
            // TarFactory.TryOpenReader 检查 BZip2 / LZip / XZ / LZW 内是否为 tar）
            ArchiveFormat.GZip or ArchiveFormat.BZip2 or ArchiveFormat.Xz
                => ReaderFactory.OpenReader(stream, options),

            ArchiveFormat.SevenZip => throw new NotSupportedException(
                "7z 是随机访问格式，SharpCompress 未提供流式 Reader，请改用 OpenArchive(...)。"),

            ArchiveFormat.Unknown or _ => throw new UnsupportedFormatException("未知格式")
        };
    }

    /// <summary>
    /// 检测文件格式并创建流式 Reader（便捷重载；Reader 被 Dispose 时会释放文件流）。
    /// </summary>
    /// <param name="path">压缩包完整路径。</param>
    /// <param name="options">读取选项。</param>
    public static IReader OpenReader(string path, ReaderOptions? options = null)
    {
        var format = Detect(path); // 先双重检测，不支持直接抛 UnsupportedFormatException

        // 走统一入口：分卷包会自动拼成单一流，直接 File.OpenRead 只会读到第一卷
        var stream = ArchiveInput.OpenRead(path);

        try
        {
            return OpenReader(format, stream, options);
        }
        catch
        {
            stream.Dispose(); // 创建 Reader 失败时释放文件流
            throw;
        }
    }

    /// <summary>
    /// 根据格式创建对应的 SharpCompress 随机访问 <see cref="IArchive"/>
    /// （7z 只能用此 API；BZip2 / XZ 无随机访问实现，压缩 tar 请走 <see cref="OpenReader"/>）。
    /// </summary>
    /// <param name="format">目标格式（来自 <see cref="Detect"/>）。</param>
    /// <param name="stream">可寻址（Seekable）的压缩包流。</param>
    /// <param name="options">读取选项。</param>
    public static IArchive OpenArchive(ArchiveFormat format, Stream stream, ReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= new ReaderOptions();

        return format switch
        {
            ArchiveFormat.Zip => new ZipFactory().OpenArchive(stream, options),
            ArchiveFormat.Rar => new RarFactory().OpenArchive(stream, options),
            ArchiveFormat.SevenZip => new SevenZipFactory().OpenArchive(stream, options),
            ArchiveFormat.GZip => new GZipFactory().OpenArchive(stream, options),
            ArchiveFormat.Tar => new TarFactory().OpenArchive(stream, options),

            ArchiveFormat.BZip2 or ArchiveFormat.Xz => throw new NotSupportedException(
                "BZip2 / XZ 无随机访问实现（.tar.bz2 / .tar.xz 请走 OpenReader 的工厂链自动解包）。"),

            ArchiveFormat.Unknown or _ => throw new UnsupportedFormatException("未知格式")
        };
    }

    // ─────────────────────────────────────────────────────────────
    // 私有辅助
    // ─────────────────────────────────────────────────────────────

    /// <summary>把流头部尽量填满缓冲区（返回实际读取字节数）。</summary>
    private static int Fill(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read <= 0)
            {
                break;
            }
            total += read;
        }
        return total;
    }

    /// <summary>判断缓冲区是否以指定魔数开头。</summary>
    private static bool StartsWith(ReadOnlySpan<byte> header, byte[] magic)
        => header.Length >= magic.Length
           && header[..magic.Length].SequenceEqual(magic);
}
