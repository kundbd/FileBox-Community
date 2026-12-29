using System.IO;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Organizing;

/// <summary>文件助手给出的建议类别。</summary>
public enum FileAssistantTipKind
{
    /// <summary>还没有"本次解压新建的目录"：先解压再整理。</summary>
    ExtractFirst,

    /// <summary>包内有子目录或工程标志文件：应保留原有目录结构。</summary>
    PreserveStructure,

    /// <summary>包内有本程序真能读取的图片：可以转格式或合成 PDF。</summary>
    ConvertImages,

    /// <summary>包内有转换引擎支持的文档：可以转成 PDF。</summary>
    ConvertDocumentsToPdf,

    /// <summary>压缩包本身体积较大：解压后占用更多，提醒预留空间。</summary>
    LargeArchive,

    /// <summary>预计解压占用超过目标磁盘可用空间。</summary>
    DiskSpaceShort,

    /// <summary>预计解压占用不小，但目标磁盘空间充足。</summary>
    DiskSpaceEnough,
}

/// <summary>建议的语气：普通信息 / 需要留意。</summary>
public enum FileAssistantTipLevel
{
    /// <summary>普通信息。</summary>
    Info,

    /// <summary>需要用户留意（可能挡住整理或解压）。</summary>
    Caution,
}

/// <summary>
/// 一条建议。只含**结构化事实**（类别、条数、字节、例子片段），
/// 句子由界面层按当前语言拼出来 —— 与分类规则"Core 不产出句子"的约定一致。
/// </summary>
/// <param name="Kind">建议类别。</param>
/// <param name="Level">语气。</param>
/// <param name="Count">相关条目数（不按条数说话的建议为 0）。</param>
/// <param name="Bytes">相关字节数：解压后总大小 / 压缩包大小（不适用为 0）。</param>
/// <param name="AvailableBytes">目标磁盘可用空间；未知为 <see langword="null"/>。</param>
/// <param name="Examples">最多 3 个具体例子（条目名或标志文件名）。</param>
public sealed record FileAssistantTip(
    FileAssistantTipKind Kind,
    FileAssistantTipLevel Level,
    int Count,
    long Bytes,
    long? AvailableBytes,
    IReadOnlyList<string> Examples);

/// <summary>
/// 建议计算用到的环境事实；全部由调用方提供，计算过程中不读文件、不联网。
/// </summary>
/// <param name="CompressedBytes">压缩包文件大小；未知为 0。</param>
/// <param name="AvailableFreeBytes">目标目录所在磁盘的可用空间；未知为 <see langword="null"/>。</param>
/// <param name="DestinationReady">是否存在本次解压新建的目录。</param>
public sealed record FileAssistantContext(
    long CompressedBytes = 0,
    long? AvailableFreeBytes = null,
    bool DestinationReady = true,
    bool AlreadyExtracted = false);

/// <summary>
/// 文件助手的**确定性**建议规则。
///
/// 与 <see cref="SmartOrganizePlanner"/> 的分工：planner 决定"文件该放进哪个分类目录、
/// 这次到底允不允许移动"，这里只回答"还有什么值得提醒用户做"。
///
/// ## 三条硬约束
///
/// 1. **纯函数**：同样输入必得同样输出 —— 不看时间、不读磁盘、不联网、不调用模型；
/// 2. **只推真实能力**：图片建议只认 <see cref="ImageFormats.ReadableExtensions"/> 里的格式，
///    文档建议只认 <see cref="DocumentKinds.CanConvert(ConverterEngine, string)"/> 认可的扩展名，
///    绝不为好看而承诺本程序做不到的转换；
/// 3. **不知道就不说**：磁盘可用空间拿不到时不给空间结论，而不是默认"够用"。
/// </summary>
public static class FileAssistantRecommendations
{
    /// <summary>压缩包达到这个大小就提醒预留空间（512 MiB）。</summary>
    public const long LargeArchiveThreshold = 512L * 1024 * 1024;

    /// <summary>解压占用达到这个大小、且空间已知时才给"空间充足"的结论（256 MiB）。</summary>
    public const long DiskSpaceHintThreshold = 256L * 1024 * 1024;

    /// <summary>每条建议最多列几个例子。</summary>
    public const int MaxExamples = 3;

    /// <summary>按固定顺序算出全部建议。</summary>
    /// <param name="entries">当前压缩包的条目。</param>
    /// <param name="context">环境事实（见 <see cref="FileAssistantContext"/>）。</param>
    public static IReadOnlyList<FileAssistantTip> Build(
        IReadOnlyList<ArchiveEntryInfo> entries,
        FileAssistantContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        context ??= new FileAssistantContext();

        var tips = new List<FileAssistantTip>();
        var totalUncompressed = SumSizes(entries);
        var normalized = entries
            .Select(static e => e.FileName.Replace('\\', '/'))
            .ToArray();

        // ① 还没有本次解压新建的目录：先解压再整理
        if (!context.DestinationReady)
        {
            tips.Add(new(
                FileAssistantTipKind.ExtractFirst,
                FileAssistantTipLevel.Caution,
                Count: 0,
                Bytes: totalUncompressed,
                AvailableBytes: context.AvailableFreeBytes,
                Examples: []));
        }

        // ② 子目录 / 工程标志文件：保留原有结构
        var nested = normalized
            .Where(static name => name.Contains('/'))
            .Take(MaxExamples)
            .ToArray();

        var markers = normalized
            .Select(static name => Path.GetFileName(name))
            .Where(SmartOrganizePlanner.IsProjectMarker)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxExamples)
            .ToArray();

        if (nested.Length > 0 || markers.Length > 0)
        {
            tips.Add(new(
                FileAssistantTipKind.PreserveStructure,
                FileAssistantTipLevel.Caution,
                Count: nested.Length + markers.Length,
                Bytes: 0,
                AvailableBytes: null,
                Examples: nested.Concat(markers).Distinct(StringComparer.Ordinal).Take(MaxExamples).ToArray()));
        }

        // ③ 图片转换：只认本程序真能读取的图片格式
        var images = entries
            .Where(static e => IsConvertibleImage(e.FileName))
            .ToArray();

        if (images.Length > 0)
        {
            tips.Add(new(
                FileAssistantTipKind.ConvertImages,
                FileAssistantTipLevel.Info,
                Count: images.Length,
                Bytes: SumSizes(images),
                AvailableBytes: null,
                Examples: Examples(images)));
        }

        // ④ 文档转 PDF：只认至少一个转换引擎支持的格式
        var documents = entries
            .Where(static e => IsConvertibleDocument(e.FileName))
            .ToArray();

        if (documents.Length > 0)
        {
            tips.Add(new(
                FileAssistantTipKind.ConvertDocumentsToPdf,
                FileAssistantTipLevel.Info,
                Count: documents.Length,
                Bytes: SumSizes(documents),
                AvailableBytes: null,
                Examples: Examples(documents)));
        }

        // ⑤ 压缩包本身很大
        if (context.CompressedBytes >= LargeArchiveThreshold)
        {
            tips.Add(new(
                FileAssistantTipKind.LargeArchive,
                FileAssistantTipLevel.Info,
                Count: 0,
                Bytes: context.CompressedBytes,
                AvailableBytes: context.AvailableFreeBytes,
                Examples: []));
        }

        // ⑥ 磁盘空间：只有拿到可用空间才下结论
        if (!context.AlreadyExtracted && context.AvailableFreeBytes is { } free && free >= 0)
        {
            if (totalUncompressed > free)
            {
                tips.Add(new(
                    FileAssistantTipKind.DiskSpaceShort,
                    FileAssistantTipLevel.Caution,
                    Count: 0,
                    Bytes: totalUncompressed,
                    AvailableBytes: free,
                    Examples: []));
            }
            else if (totalUncompressed >= DiskSpaceHintThreshold)
            {
                tips.Add(new(
                    FileAssistantTipKind.DiskSpaceEnough,
                    FileAssistantTipLevel.Info,
                    Count: 0,
                    Bytes: totalUncompressed,
                    AvailableBytes: free,
                    Examples: []));
            }
        }

        return tips;
    }

    private static long SumSizes(IEnumerable<ArchiveEntryInfo> entries)
    {
        long total = 0;
        foreach (var entry in entries)
        {
            var size = Math.Max(0, entry.Size);
            total = size > long.MaxValue - total ? long.MaxValue : total + size;
        }
        return total;
    }

    /// <summary>是否是本程序真能读取的图片（决定图片转换建议会不会出现）。</summary>
    private static bool IsConvertibleImage(string entryName)
    {
        var extension = GetExtension(entryName);
        return extension.Length > 0 && ImageFormats.ReadableExtensions.Contains(extension);
    }

    /// <summary>是否是至少一个引擎支持的文档（PDF 本身不算，它不需要转换）。</summary>
    private static bool IsConvertibleDocument(string entryName)
    {
        var fileName = Path.GetFileName(entryName.Replace('\\', '/'));

        if (DocumentKinds.Detect(fileName) is not (
                DocumentKind.Text or DocumentKind.Spreadsheet or DocumentKind.Presentation))
        {
            return false;
        }

        return DocumentKinds.CanConvert(ConverterEngine.LibreOffice, fileName)
               || DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, fileName);
    }

    /// <summary>取小写扩展名（含点）；没有则返回空串。</summary>
    private static string GetExtension(string entryName)
    {
        var fileName = Path.GetFileName(entryName.Replace('\\', '/'));
        return Path.GetExtension(fileName).ToLowerInvariant();
    }

    private static IReadOnlyList<string> Examples(IReadOnlyList<ArchiveEntryInfo> entries)
        => entries
            .Select(static e => Path.GetFileName(e.FileName.Replace('\\', '/')))
            .Take(MaxExamples)
            .ToArray();
}
