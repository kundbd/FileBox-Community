using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnZipTool.Core.IO;
using UnZipTool.Core.Scheduling;

namespace UnZipTool.Core.Automation;

/// <summary>
/// 自动解压任务的配置。
///
/// 只有一份（不是多任务管理）：监控一个文件夹，把新出现的压缩包解到指定位置。
/// 多任务需要完整的任务管理界面，而绝大多数人的需求就是"让下载目录自动解开"。
/// </summary>
/// <param name="SourceDirectory">监控的文件夹。</param>
/// <param name="OutputDirectory">解压输出目录。</param>
/// <param name="MaxExpandedBytes">
/// 单个压缩包允许的最大**展开后**体积。
///
/// 防的是"压缩炸弹"：1 MB 的包解出 100 GB 会把磁盘写满。
/// 因为整个流程无人值守，中途没人能喊停，所以必须在解压**之前**估算并拦截。
/// </param>
/// <param name="SettleSeconds">
/// 文件写入后至少等多久才算"写完"，避免抓到正在下载的半成品。
///
/// 下载中的压缩包体积还在增长，这时去解压要么失败、要么解出损坏内容。
/// 默认 120 秒：下载完的文件不会在之后两分钟里还被修改。
/// </param>
public sealed record AutoExtractOptions(
    string SourceDirectory,
    string OutputDirectory,
    long MaxExpandedBytes = 2L * 1024 * 1024 * 1024,
    int SettleSeconds = 120)
{
    /// <summary>默认设置（未配置状态）。</summary>
    public static AutoExtractOptions Empty { get; } = new(string.Empty, string.Empty);

    /// <summary>配置是否完整到可以运行。</summary>
    public bool IsUsable
        => !string.IsNullOrWhiteSpace(SourceDirectory)
           && !string.IsNullOrWhiteSpace(OutputDirectory);

    public void Validate()
    {
        if (!IsUsable) throw new ArgumentException("请填写监控目录和输出目录。");
        if (MaxExpandedBytes <= 0 || SettleSeconds < 0)
            throw new ArgumentException("单包展开上限必须大于零，稳定等待时间不得为负数。");
        AutomationFileSafety.ValidateDirectory(SourceDirectory);
        AutomationFileSafety.ValidateDirectory(OutputDirectory);
        if (StringComparer.OrdinalIgnoreCase.Equals(OutputLockRegistry.NormalizePath(SourceDirectory),
            OutputLockRegistry.NormalizePath(OutputDirectory)))
            throw new ArgumentException("监控目录与输出目录不能相同。");
    }
}

/// <summary>
/// 一个待处理的压缩包（来自扫描）。
/// </summary>
/// <param name="Path">完整路径。</param>
/// <param name="SizeBytes">文件大小。</param>
/// <param name="ModifiedUtc">最后修改时间（UTC）。</param>
/// <param name="VolumeFingerprint">分卷元数据摘要，供旧记录匹配使用。</param>
/// <param name="SourceVersion">所有源文件的身份和变更时间摘要。</param>
public sealed record CandidateArchive(string Path, long SizeBytes, DateTime ModifiedUtc,
    string? VolumeFingerprint = null, string? SourceVersion = null)
{
    /// <summary>版本摘要与分卷摘要都使用固定长度的大写十六进制。</summary>
    public static bool IsVersionDigest(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    public static CandidateArchive? Inspect(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var full = System.IO.Path.GetFullPath(path);
        if (!StringComparer.OrdinalIgnoreCase.Equals(full, ArchiveInput.GetFirstVolumePath(full))) return null;
        AutomationFileSafety.ValidatePath(full);
        var volumes = ArchiveInput.DescribeVolumes(full);
        if (volumes.Count > 0 && !StringComparer.OrdinalIgnoreCase.Equals(volumes[0], full)) return null;

        // Keep the legacy metadata digest separate for a one-time history
        // upgrade. Never persist raw file IDs. Every part contributes in order.
        using var metadata = volumes.Count == 0 ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var version = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        DateTime latest = DateTime.MinValue;
        foreach (var part in volumes.Count == 0 ? new[] { full } : volumes)
        {
            token.ThrowIfCancellationRequested();
            AutomationFileSafety.ValidatePath(part);
            var identity = FileIdentity.Read(part, token);
            version.AppendData(Encoding.ASCII.GetBytes(identity + "\n"));
            var item = new FileInfo(part);
            total = checked(total + item.Length);
            if (item.LastWriteTimeUtc > latest) latest = item.LastWriteTimeUtc;
            metadata?.AppendData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
                $"{item.Name.ToUpperInvariant()}|{item.Length}|{item.LastWriteTimeUtc.Ticks}\n")));
        }
        token.ThrowIfCancellationRequested();
        return new(full, total, latest,
            metadata is null ? null : Convert.ToHexString(metadata.GetHashAndReset()),
            Convert.ToHexString(version.GetHashAndReset()));
    }

    // Hold shared read handles until preflight, verification and extraction finish.
    public IDisposable OpenStable(CancellationToken token = default)
    {
        var handles = new ReadHandles();
        try
        {
            var volumes = ArchiveInput.DescribeVolumes(Path);
            foreach (var part in volumes.Count == 0 ? new[] { Path } : volumes)
            {
                token.ThrowIfCancellationRequested();
                AutomationFileSafety.ValidatePath(part);
                handles.Files.Add(File.Open(part, FileMode.Open, FileAccess.Read, FileShare.Read));
            }
            EnsureUnchanged(token);
            return handles;
        }
        catch { handles.Dispose(); throw; }
    }

    public void EnsureUnchanged(CancellationToken token = default)
    {
        if (this != Inspect(Path, token)) throw new IOException("源文件在扫描后发生变化，请重新扫描。");
    }

    private sealed class ReadHandles : IDisposable
    {
        internal List<FileStream> Files { get; } = [];
        public void Dispose() { foreach (var file in Files) file.Dispose(); }
    }
}

/// <summary>
/// 已处理过的压缩包记录（用于避免重复解压）。
///
/// 在路径、大小和修改时间之外记录文件身份及变更时间摘要，
/// 以便识别保留原始时间且大小相同的新版本。
/// </summary>
/// <param name="Path">完整路径。</param>
/// <param name="SizeBytes">处理时的大小。</param>
/// <param name="ModifiedUtc">处理时的修改时间。</param>
/// <param name="ExtractedUtc">实际解压完成的时间。</param>
/// <param name="OutputDirectory">本次运行的输出根目录。旧记录没有此字段。</param>
/// <param name="VolumeFingerprint">所有分卷的名称、大小和写入时间摘要。</param>
/// <param name="SourceVersion">源文件的版本摘要。旧记录没有该字段。</param>
public sealed record ProcessedArchive(
    string Path,
    long SizeBytes,
    DateTime ModifiedUtc,
    DateTime ExtractedUtc,
    string? OutputDirectory = null,
    string? VolumeFingerprint = null,
    string? SourceVersion = null);

/// <summary>
/// 自动解压的**纯判定逻辑**。
///
/// 刻意与文件系统、解压服务解耦：输入是"扫描到的文件列表 + 已处理记录"，
/// 输出是"这一轮该处理哪些"。这样这段规则可以被完整单元测试覆盖 ——
/// 而它恰恰是最需要测的部分（跳过/重复/体积上限判断错了，
/// 用户会在无人值守的情况下丢掉文件或写满磁盘）。
/// </summary>
public static class AutoExtractPlanner
{
    /// <summary>
    /// 从扫描结果里挑出本轮需要处理的压缩包。
    /// </summary>
    /// <param name="candidates">扫描到的文件。</param>
    /// <param name="processed">已处理记录。</param>
    /// <param name="nowUtc">当前时间（UTC）。</param>
    /// <param name="options">配置。</param>
    public static IReadOnlyList<CandidateArchive> SelectPending(
        IReadOnlyList<CandidateArchive> candidates,
        IReadOnlyList<ProcessedArchive> processed,
        DateTime nowUtc,
        AutoExtractOptions options)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(processed);
        ArgumentNullException.ThrowIfNull(options);

        var settle = TimeSpan.FromSeconds(Math.Max(0, options.SettleSeconds));

        // 已处理集合：用大小写不敏感比较，因为 Windows 路径不区分大小写
        var done = new HashSet<(string Path, long Size, long Ticks, string? Parts, string? Version)>(
            processed.Where(p => p.OutputDirectory is null || StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(p.OutputDirectory), Path.TrimEndingDirectorySeparator(options.OutputDirectory)))
                .Select(static p => (p.Path, p.SizeBytes, p.ModifiedUtc.Ticks, p.VolumeFingerprint, p.SourceVersion)),
            new DoneComparer());

        return candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Path))
            // ① 太新的先不动：可能还在下载
            .Where(c => nowUtc - c.ModifiedUtc >= settle)
            // ② 仅跳过同一版本、同一输出目录已完成的任务。
            .Where(c => !done.Contains((c.Path, c.SizeBytes, c.ModifiedUtc.Ticks, c.VolumeFingerprint, c.SourceVersion)))
            .OrderBy(static c => c.ModifiedUtc)
            .ToArray();
    }

    /// <summary>
    /// 展开后的体积是否超出上限。
    ///
    /// 在**解压之前**调用：压缩包头部通常记录了每个条目的原始大小，
    /// 据此求和即可判断，不必真的解开。
    /// </summary>
    /// <param name="expandedBytes">所有条目解压后的合计字节数。</param>
    /// <param name="maxBytes">上限；<c>&lt;= 0</c> 表示不限制。</param>
    public static bool ExceedsSizeLimit(long expandedBytes, long maxBytes)
        => maxBytes > 0 && expandedBytes > maxBytes;

    /// <summary>给人看的体积文案。</summary>
    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F1} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F0} KB",
        _ => $"{bytes} B",
    };

    private sealed class DoneComparer : IEqualityComparer<(string Path, long Size, long Ticks, string? Parts, string? Version)>
    {
        public bool Equals((string Path, long Size, long Ticks, string? Parts, string? Version) x,
            (string Path, long Size, long Ticks, string? Parts, string? Version) y)
            => x.Size == y.Size
               && x.Ticks == y.Ticks
               && x.Parts == y.Parts
               && x.Version == y.Version
               && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Path, long Size, long Ticks, string? Parts, string? Version) obj)
            => HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path),
                obj.Size,
                obj.Ticks,
                obj.Parts,
                obj.Version);
    }
}
