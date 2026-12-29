using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using SharpCompress.Archives;
using SharpCompress.Readers;
using UnZipTool.Core.Exceptions;

namespace UnZipTool.Core.IO;

/// <summary>
/// 打开归档文件。按字节切分的卷先拼成一条可寻址的流，
/// 原生 RAR 分卷则保留每卷独立的头部，按编号传给解码器。
/// </summary>
public static partial class ArchiveInput
{
    [GeneratedRegex(@"^(?<stem>.+)\.part(?<number>[0-9]+)\.rar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RarPartName();

    // Native RAR volumes each have a header. They must be passed individually to
    // the decoder, unlike .zip.001 or .7z.001 which are raw slices of one stream.
    internal static IArchive OpenArchive(string path, Stream stream, ReaderOptions options)
    {
        if (!RarPartName().IsMatch(Path.GetFileName(path)))
            return ArchiveFactory.OpenArchive(stream, options);
        var parts = DiscoverRarParts(path);
        return SharpCompress.Archives.Rar.RarArchive.OpenArchive(
            parts.Select(p => new FileInfo(p)), options with { LeaveStreamOpen = false });
    }

    internal static long CompressedLength(string path, Stream stream) =>
        RarPartName().IsMatch(Path.GetFileName(path))
            ? DiscoverRarParts(path).Sum(p => new FileInfo(p).Length)
            : stream.Length;

    private static List<string> DiscoverRarParts(string path)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)!;
        var stem = RarPartName().Match(Path.GetFileName(full)).Groups["stem"].Value;
        var parts = new SortedDictionary<int, string>();
        foreach (string candidate in Directory.EnumerateFiles(directory, stem + ".part*.rar"))
        {
            var match = RarPartName().Match(Path.GetFileName(candidate));
            if (!match.Success || !string.Equals(match.Groups["stem"].Value, stem, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!int.TryParse(match.Groups["number"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                || index < 1 || !parts.TryAdd(index, candidate))
                throw new ArchiveServiceException($"RAR 分卷编号有误或重复：{Path.GetFileName(candidate)}");
            ArchivePathGuard.ValidateRoot(candidate);
        }
        if (parts.Count == 0 || !parts.ContainsKey(1))
            throw new ArchiveServiceException($"找不到 RAR 第一卷，请将 {stem} 的所有分卷放入同一目录。");
        int expected = 1;
        foreach (int number in parts.Keys)
        {
            if (number != expected) throw new ArchiveServiceException($"RAR 分卷不完整，缺少第 {expected} 卷。");
            expected++;
        }
        return parts.Values.ToList();
    }

    /// <summary>
    /// 打开文件或按字节切分的分卷流。原生 RAR 分卷由 OpenArchive 处理。
    ///
    /// 传任意一卷都可以：<see cref="MultiVolumeStream.Open"/> 会归位到第一卷，
    /// 并在卷号不连续时给出明确提示（而不是解到一半才发现缺卷）。
    /// </summary>
    /// <param name="path">压缩包路径，或分卷包的任意一卷。</param>
    /// <exception cref="Exceptions.ArchiveServiceException">分卷缺失或不完整。</exception>
    public static Stream OpenRead(string path)
        => MultiVolumeStream.IsVolumePart(path)
            ? MultiVolumeStream.Open(path)
            : File.OpenRead(path);

    /// <summary>识别按字节切分的分卷与原生 .partNN.rar 卷。</summary>
    public static bool IsVolumePart(string path) =>
        MultiVolumeStream.IsVolumePart(path) || RarPartName().IsMatch(Path.GetFileName(path));

    public static string GetFirstVolumePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (MultiVolumeStream.IsVolumePart(full))
            return Path.Combine(Path.GetDirectoryName(full)!, MultiVolumeStream.GetLogicalName(full) + ".001");
        var match = RarPartName().Match(Path.GetFileName(full));
        if (match.Success)
        {
            // Grouping is also used by drag and drop. Defer any missing-part
            // diagnostic to the worker that opens the archive.
            var width = match.Groups["number"].Length;
            for (var pad = width; pad >= 1; pad--)
            {
                var first = Path.Combine(Path.GetDirectoryName(full)!,
                    match.Groups["stem"].Value + ".part" + "1".PadLeft(pad, '0') + ".rar");
                if (File.Exists(first)) return first;
            }
        }
        return full;
    }

    /// <summary>列出一个分卷包的全部卷路径，非分卷返回空列表。</summary>
    public static IReadOnlyList<string> DescribeVolumes(string path)
    {
        if (MultiVolumeStream.IsVolumePart(path)) return MultiVolumeStream.DiscoverVolumes(path);
        return RarPartName().IsMatch(Path.GetFileName(path)) ? DiscoverRarParts(path) : [];
    }

    /// <summary>
    /// 由压缩包路径推出"基名"，用于拼默认解压目录。
    ///
    /// <c>备份.zip.001</c> → <c>备份</c>；<c>备份.tar.gz.001</c> → <c>备份.tar</c>
    /// （与不分卷的 <c>备份.tar.gz</c> → <c>备份.tar</c> 保持同一规则）。
    ///
    /// 必须先把卷号剥掉再取扩展名：<c>Path.GetFileNameWithoutExtension("备份.zip.001")</c>
    /// 得到的是 <c>备份.zip</c>，拼出来的目录会叫「备份.zip_解压后」——
    /// 那是用户从没起过的名字。
    /// </summary>
    public static string GetArchiveBaseName(string path)
    {
        var name = MultiVolumeStream.GetLogicalName(path);
        var match = RarPartName().Match(name);
        return match.Success ? match.Groups["stem"].Value : Path.GetFileNameWithoutExtension(name);
    }
}
