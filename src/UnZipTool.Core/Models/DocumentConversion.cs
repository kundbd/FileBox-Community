using System;
using System.Collections.Generic;
using System.IO;

namespace UnZipTool.Core.Models;

/// <summary>可转换的文档类别。</summary>
public enum DocumentKind
{
    /// <summary>文字处理文档（Word / ODF / RTF / 纯文本）。</summary>
    Text,

    /// <summary>电子表格（Excel / ODS / CSV）。</summary>
    Spreadsheet,

    /// <summary>演示文稿（PowerPoint / ODP）。</summary>
    Presentation,

    /// <summary>图片，可转 PDF。</summary>
    Image,

    /// <summary>已经是 PDF。</summary>
    Pdf,

    /// <summary>无法识别。</summary>
    Unknown,
}

/// <summary>转换引擎种类。</summary>
public enum ConverterEngine
{
    /// <summary>无可用引擎。</summary>
    None,

    /// <summary>LibreOffice（无头模式）。免费、覆盖格式最广，但需要单独安装。</summary>
    LibreOffice,

    /// <summary>Microsoft Office（COM 自动化）。复用已装的 Office，但要求客户也装。</summary>
    MicrosoftOffice,
}

/// <summary>
/// 一次转换请求。
/// </summary>
/// <param name="SourcePath">源文件。</param>
/// <param name="DestinationPath">输出路径（决定输出格式，如 .pdf）。</param>
public sealed record ConvertOptions(string SourcePath, string DestinationPath)
{
    /// <summary>询问覆盖前记录的已有文件。空集合只允许新建。</summary>
    public IO.OutputApproval? ApprovedOutputs { get; init; }
}

/// <summary>转换结果。</summary>
/// <param name="DestinationPath">输出文件路径。</param>
/// <param name="Engine">实际使用的引擎。</param>
/// <param name="Elapsed">耗时。</param>
public sealed record ConvertResult(string DestinationPath, ConverterEngine Engine, TimeSpan Elapsed)
{
    /// <summary>一句话摘要。</summary>
    public string Describe()
        => $"已转换 {Path.GetFileName(DestinationPath)}"
           + $"（{EngineName(Engine)}，耗时 {Elapsed.TotalSeconds:F1} 秒）";

    /// <summary>引擎显示名。</summary>
    public static string EngineName(ConverterEngine engine) => engine switch
    {
        ConverterEngine.LibreOffice => "LibreOffice",
        ConverterEngine.MicrosoftOffice => "Microsoft Office",
        _ => "无",
    };
}

/// <summary>
/// 文档类型识别 + 能力说明。
///
/// 集中在这里而不是散落各处：界面要提示"这个格式能不能转"、
/// 引擎要判断"我支不支持"，两处必须用同一套判断，否则会出现
/// "界面说可以、点了却失败"这种最伤信任的组合。
/// </summary>
public static class DocumentKinds
{
    private static readonly Dictionary<string, DocumentKind> ByExtension =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // 文字处理
            [".doc"] = DocumentKind.Text,
            [".docx"] = DocumentKind.Text,
            [".rtf"] = DocumentKind.Text,
            [".odt"] = DocumentKind.Text,
            [".txt"] = DocumentKind.Text,
            [".md"] = DocumentKind.Text,

            // 电子表格
            [".xls"] = DocumentKind.Spreadsheet,
            [".xlsx"] = DocumentKind.Spreadsheet,
            [".ods"] = DocumentKind.Spreadsheet,
            [".csv"] = DocumentKind.Spreadsheet,

            // 演示文稿
            [".ppt"] = DocumentKind.Presentation,
            [".pptx"] = DocumentKind.Presentation,
            [".odp"] = DocumentKind.Presentation,

            // 图片
            [".png"] = DocumentKind.Image,
            [".jpg"] = DocumentKind.Image,
            [".jpeg"] = DocumentKind.Image,
            [".bmp"] = DocumentKind.Image,
            [".gif"] = DocumentKind.Image,
            [".tif"] = DocumentKind.Image,
            [".tiff"] = DocumentKind.Image,
            [".webp"] = DocumentKind.Image,

            // PDF
            [".pdf"] = DocumentKind.Pdf,
        };

    /// <summary>识别文档类别。</summary>
    public static DocumentKind Detect(string path)
        => ByExtension.TryGetValue(Path.GetExtension(path), out var kind)
            ? kind
            : DocumentKind.Unknown;

    /// <summary>类别显示名。</summary>
    public static string DisplayName(DocumentKind kind) => kind switch
    {
        DocumentKind.Text => "文字文档",
        DocumentKind.Spreadsheet => "电子表格",
        DocumentKind.Presentation => "演示文稿",
        DocumentKind.Image => "图片",
        DocumentKind.Pdf => "PDF",
        _ => "未知类型",
    };

    /// <summary>
    /// 该引擎能否处理这个**具体文件**。
    ///
    /// 这里刻意按扩展名逐个判断，而不是按"文档类别"：
    /// 类别的粒度太粗，会把「Office 能转 .docx」错误地推广成「Office 能转 .odt」，
    /// 结果是只装了 Office 的用户被引导去转 ODF，点了必然失败。
    /// 能力判断错一次，用户就再也不信这个功能了。
    /// </summary>
    public static bool CanConvert(ConverterEngine engine, string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();

        return engine switch
        {
            // LibreOffice 解析 ODF 与微软格式都没问题，还支持图片转 PDF
            ConverterEngine.LibreOffice => SupportedByLibreOffice.Contains(extension),

            // Office COM 只认微软自家格式。ODF / Markdown / 纯文本一律不行 ——
            // 它们不在 Office 的"打开"支持范围内，硬试只会抛 COM 异常
            ConverterEngine.MicrosoftOffice => SupportedByOffice.Contains(extension),

            _ => false,
        };
    }

    private static readonly HashSet<string> SupportedByLibreOffice = new(StringComparer.OrdinalIgnoreCase)
    {
        // 文字处理
        ".doc", ".docx", ".rtf", ".odt", ".txt", ".md",
        // 电子表格
        ".xls", ".xlsx", ".ods", ".csv",
        // 演示文稿
        ".ppt", ".pptx", ".odp",
        // 图片
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp",
    };

    private static readonly HashSet<string> SupportedByOffice = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx",
        ".xls", ".xlsx",
        ".ppt", ".pptx",
    };

    /// <summary>该引擎能否处理这类文档（粗略判断，仅用于界面分类提示）。</summary>
    public static bool CanConvert(ConverterEngine engine, DocumentKind kind) => engine switch
    {
        ConverterEngine.LibreOffice =>
            kind is DocumentKind.Text or DocumentKind.Spreadsheet
                or DocumentKind.Presentation or DocumentKind.Image,

        // Office 确实能处理这三类文档，但只限微软自家格式 ——
        // 需要精确判断时请用接受路径的重载
        ConverterEngine.MicrosoftOffice =>
            kind is DocumentKind.Text or DocumentKind.Spreadsheet or DocumentKind.Presentation,

        _ => false,
    };

    /// <summary>当前可转换的扩展名清单（供界面提示）。</summary>
    public static IReadOnlyList<string> SupportedExtensions(ConverterEngine engine)
    {
        var set = engine switch
        {
            ConverterEngine.LibreOffice => SupportedByLibreOffice,
            ConverterEngine.MicrosoftOffice => SupportedByOffice,
            _ => [],
        };

        return set.OrderBy(ext => ext, StringComparer.Ordinal).ToList();
    }
}
