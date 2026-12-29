using System;
using System.Collections.Generic;
using System.IO;

namespace UnZipTool.Core.Models;

/// <summary>
/// 可创建的压缩包格式。
///
/// 文件盒子提供的创建格式。
/// 普通归档使用 SharpCompress，加密 ZIP 使用 SharpZipLib。
/// 当前 SharpCompress 0.48.0 已包含 SevenZipWriter；这里的 7z 使用自研
/// 归档写入器和该库的 LZMA 编码器，只提供标准压缩级别。
/// </summary>
public enum ArchiveWriteFormat
{
    /// <summary>ZIP：兼容性最好，Windows 原生支持，默认选择。</summary>
    Zip,

    /// <summary>TAR：仅打包不压缩，多用于 Unix 归档。</summary>
    Tar,

    /// <summary>tar.gz：Unix 上最常见的「打包 + 压缩」组合。</summary>
    TarGz,

    /// <summary>tar.bz2：压缩率高于 gz，速度较慢。</summary>
    TarBz2,

    /// <summary>gz：单文件压缩，不含归档结构（一次只能压一个文件）。</summary>
    Gz,
    /// <summary>自研 7z 写入器首版：标准档、无密码、不分卷。</summary>
    SevenZip,
}

/// <summary>压缩级别。映射到各格式自身的档位，不追求跨格式数值对齐。</summary>
public enum ArchiveCompressionLevel
{
    /// <summary>快速：优先速度。</summary>
    Fast,

    /// <summary>标准：速度与压缩率的平衡点，默认。</summary>
    Normal,

    /// <summary>最大：优先压缩率，耗时明显增加。</summary>
    Maximum,
}

/// <summary>
/// 枚举的展示信息。
///
/// 为什么做成扩展方法而不是在界面层用转换器：
/// ComboBox 的"选中项呈现框"里用 <c>{StaticResource}</c> 转换器解析不到资源，
/// 会导致下拉框显示空白（最小复现已确认）。绑定数据对象自己的属性则稳定可靠，
/// 所以显示文案跟着枚举走。
/// </summary>
public static class ArchiveCompressionLevels
{
    /// <summary>显示名（ComboBox 通过 DisplayMemberPath 绑定这个属性）。</summary>
    public static string DisplayName(this ArchiveCompressionLevel level) => level switch
    {
        ArchiveCompressionLevel.Fast => "快速（体积较大）",
        ArchiveCompressionLevel.Maximum => "最大（耗时较长）",
        _ => "标准（推荐）",
    };
}

/// <summary>
/// 分卷大小的预设档位（界面用下拉框选择）。
///
/// 实际传给服务层的是字节数（<see cref="ArchiveCreateOptions.VolumeSizeBytes"/>），
/// 这样单元测试可以直接用小体积（例如 64 KB）验证切分，不必真的写几百 MB。
/// </summary>
public enum ArchiveVolumeSize
{
    /// <summary>不分卷，输出单个压缩包。</summary>
    None,

    /// <summary>每卷 10 MB：适合邮件附件、微信传输。</summary>
    Mb10,

    /// <summary>每卷 50 MB。</summary>
    Mb50,

    /// <summary>每卷 100 MB：网盘上传最常见的限制档位。</summary>
    Mb100,

    /// <summary>每卷 700 MB：CD-R 容量。</summary>
    Mb700,

    /// <summary>每卷 1 GB。</summary>
    Mb1024,

    /// <summary>每卷 2 GB。</summary>
    Mb2048,
}

/// <summary>分卷档位的展示信息与换算。与压缩级别同理，做成扩展方法供 ComboBox 绑定。</summary>
public static class ArchiveVolumeSizes
{
    private const long Mb = 1024L * 1024L;

    /// <summary>全部档位（界面按此顺序展示）。</summary>
    public static IReadOnlyList<ArchiveVolumeSize> All { get; } =
    [
        ArchiveVolumeSize.None,
        ArchiveVolumeSize.Mb10,
        ArchiveVolumeSize.Mb50,
        ArchiveVolumeSize.Mb100,
        ArchiveVolumeSize.Mb700,
        ArchiveVolumeSize.Mb1024,
        ArchiveVolumeSize.Mb2048,
    ];

    /// <summary>显示名（ComboBox 通过 DisplayMemberPath 绑定这个属性）。</summary>
    public static string DisplayName(this ArchiveVolumeSize size) => size switch
    {
        ArchiveVolumeSize.Mb10 => "10 MB",
        ArchiveVolumeSize.Mb50 => "50 MB",
        ArchiveVolumeSize.Mb100 => "100 MB（网盘常见）",
        ArchiveVolumeSize.Mb700 => "700 MB（CD）",
        ArchiveVolumeSize.Mb1024 => "1 GB",
        ArchiveVolumeSize.Mb2048 => "2 GB",
        _ => "不分卷",
    };

    /// <summary>换算成字节数；<see cref="ArchiveVolumeSize.None"/> 返回 0 表示不分卷。</summary>
    public static long ToBytes(this ArchiveVolumeSize size) => size switch
    {
        ArchiveVolumeSize.Mb10 => 10 * Mb,
        ArchiveVolumeSize.Mb50 => 50 * Mb,
        ArchiveVolumeSize.Mb100 => 100 * Mb,
        ArchiveVolumeSize.Mb700 => 700 * Mb,
        ArchiveVolumeSize.Mb1024 => 1024 * Mb,
        ArchiveVolumeSize.Mb2048 => 2048 * Mb,
        _ => 0,
    };

    /// <summary>由字节数反推档位（用于把已有设置读回界面）。匹配不上时退化为不分卷。</summary>
    public static ArchiveVolumeSize FromBytes(long bytes)
    {
        foreach (var size in All)
        {
            if (size.ToBytes() == bytes)
            {
                return size;
            }
        }

        return ArchiveVolumeSize.None;
    }
}

/// <summary>
/// 一次「创建压缩包」请求的参数。
/// </summary>
/// <param name="SourcePaths">要打包的文件 / 目录（目录会递归包含）。</param>
/// <param name="DestinationPath">输出压缩包路径。</param>
/// <param name="Format">输出格式。</param>
/// <param name="Level">压缩级别。</param>
/// <param name="IncludeRootFolder">
/// 是否把源目录本身作为顶层节点打进去。
/// <c>true</c>（默认）：选择名为 <c>项目</c> 的文件夹会得到 <c>项目\...</c>，解压后不会散落一地；
/// <c>false</c>：只打包目录内容。
/// </param>
/// <param name="VolumeSizeBytes">
/// 分卷的每卷字节数；<c>0</c>（默认）表示不分卷。
///
/// 分卷是**纯字节切分**：产物为 <c>名字.zip.001</c>、<c>名字.zip.002</c>……
/// 适用于 ZIP、TAR、tar.gz、tar.bz2 与 gz。详见 <see cref="IO.SplittingStream"/>。
/// </param>
public sealed record ArchiveCreateOptions(
    IReadOnlyList<string> SourcePaths,
    string DestinationPath,
    ArchiveWriteFormat Format = ArchiveWriteFormat.Zip,
    ArchiveCompressionLevel Level = ArchiveCompressionLevel.Normal,
    bool IncludeRootFolder = true,
    long VolumeSizeBytes = 0,
    string? Password = null)
{
    /// <summary>输出确认前记录的文件版本与分卷集合。临时输出不得沿用外层的确认。</summary>
    public UnZipTool.Core.IO.OutputApproval? ApprovedOutputs { get; init; }

    public override string ToString() => $"ArchiveCreateOptions {{ Format = {Format}, SourceCount = {SourcePaths.Count}, IsSplit = {IsSplit}, Encrypted = {!string.IsNullOrEmpty(Password)} }}";
    /// <summary>是否要求分卷输出。</summary>
    public bool IsSplit => VolumeSizeBytes > 0;
}

/// <summary>压缩结果。</summary>
/// <param name="DestinationPath">输出文件路径（分卷时为第一卷的"基础名"，如 <c>x.zip</c>）。</param>
/// <param name="EntryCount">写入的条目数（不含目录条目）。</param>
/// <param name="SourceBytes">原始总字节数。</param>
/// <param name="ArchiveBytes">压缩包总字节数（分卷时为各卷之和）。</param>
/// <param name="VolumePaths">分卷产物路径（按顺序）；不分卷时为空。</param>
public sealed record ArchiveCreateResult(
    string DestinationPath,
    int EntryCount,
    long SourceBytes,
    long ArchiveBytes,
    IReadOnlyList<string>? VolumePaths = null)
{
    /// <summary>压缩率（%）。原始为 0 时返回 0，避免除零。</summary>
    public double CompressionRatio =>
        SourceBytes <= 0 ? 0 : (1.0 - ArchiveBytes / (double)SourceBytes) * 100.0;

    /// <summary>是否为分卷产物。</summary>
    public bool IsSplit => VolumePaths is { Count: > 0 };

    /// <summary>卷数；不分卷时为 1。</summary>
    public int VolumeCount => VolumePaths is { Count: > 0 } paths ? paths.Count : 1;

    /// <summary>一句话摘要，供状态栏与结果提示直接使用。</summary>
    public string Describe()
    {
        if (EntryCount == 0)
        {
            var volumes = IsSplit ? $"，切成 {VolumeCount} 卷" : string.Empty;
            return $"已创建 {Path.GetFileName(DestinationPath)}：仅含目录，{FormatSize(ArchiveBytes)}{volumes}";
        }

        var head = IsSplit
            ? $"已创建 {Path.GetFileName(DestinationPath)}：{EntryCount} 个文件，"
              + $"{FormatSize(SourceBytes)} → {FormatSize(ArchiveBytes)}"
              + $"（省 {CompressionRatio:0.#}%），切成 {VolumeCount} 卷"
            : $"已创建 {Path.GetFileName(DestinationPath)}：{EntryCount} 个文件，"
              + $"{FormatSize(SourceBytes)} → {FormatSize(ArchiveBytes)}"
              + $"（省 {CompressionRatio:0.#}%）";

        if (CompressionRatio < 0) head = head.Replace($"（省 {CompressionRatio:0.#}%）", "（小文件归档开销大于压缩节省）");
        return head;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F1} KB",
        _ => $"{bytes} B"
    };
}

/// <summary>
/// 压缩格式的展示信息。
/// 与 <see cref="ArchiveCompressionLevels"/> 同理：做成扩展属性是为了
/// ComboBox 能通过 DisplayMemberPath 直接绑定，避开转换器在选中项上解析失败的问题。
/// </summary>
public static class ArchiveWriteFormatDisplay
{
    /// <summary>显示名（ComboBox 通过 DisplayMemberPath 绑定这个属性）。</summary>
    public static string DisplayName(this ArchiveWriteFormat format)
        => ArchiveWriteFormats.DisplayName(format);
}
/// <summary>格式能力查询。界面据此禁用不可用的选项，避免给出做不到的承诺。</summary>
public static class ArchiveWriteFormats
{
    /// <summary>全部可选格式（界面按此顺序展示）。</summary>
    public static IReadOnlyList<ArchiveWriteFormat> All { get; } =
    [
        ArchiveWriteFormat.Zip,
        ArchiveWriteFormat.SevenZip,
        ArchiveWriteFormat.TarGz,
        ArchiveWriteFormat.TarBz2,
        ArchiveWriteFormat.Tar,
        ArchiveWriteFormat.Gz,
    ];

    /// <summary>格式的显示名。</summary>
    public static string DisplayName(ArchiveWriteFormat format) => format switch
    {
        ArchiveWriteFormat.Zip => "ZIP（.zip，兼容性最好）",
        ArchiveWriteFormat.SevenZip => "7z（.7z，标准压缩）",
        ArchiveWriteFormat.Tar => "TAR（.tar，仅打包不压缩）",
        ArchiveWriteFormat.TarGz => "tar.gz（.tar.gz）",
        ArchiveWriteFormat.TarBz2 => "tar.bz2（.tar.bz2）",
        ArchiveWriteFormat.Gz => "gz（.gz，仅单文件）",
        _ => format.ToString(),
    };

    /// <summary>输出文件应有的扩展名。</summary>
    public static string Extension(ArchiveWriteFormat format) => format switch
    {
        ArchiveWriteFormat.Zip => ".zip",
        ArchiveWriteFormat.SevenZip => ".7z",
        ArchiveWriteFormat.Tar => ".tar",
        ArchiveWriteFormat.TarGz => ".tar.gz",
        ArchiveWriteFormat.TarBz2 => ".tar.bz2",
        ArchiveWriteFormat.Gz => ".gz",
        _ => ".zip",
    };

    /// <summary>
    /// 是否为「纯压缩流」格式：只能容纳一个文件。
    /// 界面据此限制源选择（多选时给出明确提示，而不是静默只压第一个）。
    /// </summary>
    public static bool IsSingleFileOnly(ArchiveWriteFormat format)
        => format == ArchiveWriteFormat.Gz;
}
