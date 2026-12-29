using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UnZipTool.Core.Models;

/// <summary>
/// 文档转换的目标格式。
///
/// 支持范围由当前源扩展名、文档类别及本机已安装的引擎共同决定。
/// </summary>
public enum DocumentTargetFormat
{
    Pdf,

    // ── 文字文档（Word / ODF / RTF / 纯文本）──
    Txt,
    Html,
    Rtf,
    Docx,
    Doc,
    Odt,
    Xml,

    // ── 电子表格 ──
    Csv,
    Xlsx,
    Xls,
    Ods,

    // ── 演示文稿 ──
    Pptx,
    Ppt,
    Odp,
}

/// <summary>
/// 目标格式的能力与约束。
/// </summary>
/// <param name="Format">格式。</param>
/// <param name="Extension">输出扩展名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Hint">给用户的一句话说明。</param>
public sealed record DocumentTarget(
    DocumentTargetFormat Format,
    string Extension,
    string DisplayName,
    string Hint);

/// <summary>
/// 文档目标格式目录。Office 按应用调用导出或另存为，LibreOffice 使用无头转换。
/// 具体组合见下方两个引擎的判断方法。PDF 仅作为输出格式。
/// </summary>
public static class DocumentTargets
{
    private static readonly Dictionary<DocumentTargetFormat, DocumentTarget> Catalog = new()
    {
        [DocumentTargetFormat.Pdf] = new(DocumentTargetFormat.Pdf, ".pdf", "PDF（.pdf）",
            "保留页面布局，适合阅读或打印。"),

        [DocumentTargetFormat.Txt] = new(DocumentTargetFormat.Txt, ".txt", "纯文本（.txt）",
            "只保留文字，丢失所有排版、图片与表格。"),

        [DocumentTargetFormat.Html] = new(DocumentTargetFormat.Html, ".html", "网页（.html）",
            "保留基本结构与样式，可用浏览器打开。"),

        [DocumentTargetFormat.Rtf] = new(DocumentTargetFormat.Rtf, ".rtf", "富文本（.rtf）",
            "保留基本排版，兼容性好。"),

        [DocumentTargetFormat.Docx] = new(DocumentTargetFormat.Docx, ".docx", "Word 文档（.docx）",
            "转为 Word 格式，便于继续编辑。"),

        [DocumentTargetFormat.Doc] = new(DocumentTargetFormat.Doc, ".doc", "Word 97-2003（.doc）",
            "旧版 Word 格式，供老版本 Office 打开。"),

        [DocumentTargetFormat.Odt] = new(DocumentTargetFormat.Odt, ".odt", "ODF 文本文档（.odt）",
            "LibreOffice / OpenOffice 的原生格式。"),

        [DocumentTargetFormat.Xml] = new(DocumentTargetFormat.Xml, ".xml",
            "XML（.xml）",
            "供程序读取。Word 和 Excel 使用不同的 XML 格式。"),

        [DocumentTargetFormat.Csv] = new(DocumentTargetFormat.Csv, ".csv", "逗号分隔值（.csv）",
            "导出为纯文本，只保留一张工作表。"),

        [DocumentTargetFormat.Xlsx] = new(DocumentTargetFormat.Xlsx, ".xlsx", "Excel 工作簿（.xlsx）",
            "转为 Excel 格式。"),

        [DocumentTargetFormat.Xls] = new(DocumentTargetFormat.Xls, ".xls", "Excel 97-2003（.xls）",
            "旧版 Excel 格式。"),

        [DocumentTargetFormat.Ods] = new(DocumentTargetFormat.Ods, ".ods", "ODF 电子表格（.ods）",
            "LibreOffice / OpenOffice 的原生表格格式。"),

        [DocumentTargetFormat.Pptx] = new(DocumentTargetFormat.Pptx, ".pptx",
            "PowerPoint 演示文稿（.pptx）", "转为 PowerPoint 格式。"),

        [DocumentTargetFormat.Ppt] = new(DocumentTargetFormat.Ppt, ".ppt",
            "PowerPoint 97-2003（.ppt）", "旧版 PowerPoint 格式。"),

        [DocumentTargetFormat.Odp] = new(DocumentTargetFormat.Odp, ".odp",
            "ODF 演示文稿（.odp）", "LibreOffice / OpenOffice 的原生演示格式。"),
    };

    /// <summary>取目标格式信息。</summary>
    public static DocumentTarget Get(DocumentTargetFormat format) => Catalog[format];

    /// <summary>显示名。</summary>
    public static string DisplayName(DocumentTargetFormat format) => Catalog[format].DisplayName;

    /// <summary>输出扩展名。</summary>
    public static string Extension(DocumentTargetFormat format) => Catalog[format].Extension;

    /// <summary>从扩展名反查目标格式；不认识则返回 <see langword="null"/>。</summary>
    public static DocumentTargetFormat? FromExtension(string extension)
    {
        var normalized = extension.StartsWith('.') ? extension : "." + extension;

        foreach (var pair in Catalog)
        {
            if (string.Equals(pair.Value.Extension, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Key;
            }
        }

        return null;
    }

    /// <summary>
    /// 某引擎能否把这类文档转成该目标格式。**这是可行性矩阵的唯一来源。**
    ///
    /// 当前软件版本及可用导出过滤器也可能影响实际结果。
    /// </summary>
    /// <param name="engine">引擎。</param>
    /// <param name="kind">源文档类别。</param>
    /// <param name="target">目标格式。</param>
    public static bool CanConvert(ConverterEngine engine, DocumentKind kind, DocumentTargetFormat target)
    {
        if (engine == ConverterEngine.LibreOffice)
        {
            return CanConvertWithLibreOffice(kind, target);
        }

        if (engine == ConverterEngine.MicrosoftOffice)
        {
            return CanConvertWithOffice(kind, target);
        }

        return false;
    }

    private static bool CanConvertWithOffice(DocumentKind kind, DocumentTargetFormat target)
        => kind switch
        {
            // 仅列出 Word 导出适配器提供的格式。
            DocumentKind.Text => target is DocumentTargetFormat.Pdf
                or DocumentTargetFormat.Txt
                or DocumentTargetFormat.Html
                or DocumentTargetFormat.Rtf
                or DocumentTargetFormat.Docx
                or DocumentTargetFormat.Doc
                or DocumentTargetFormat.Odt
                or DocumentTargetFormat.Xml,

            // Excel
            DocumentKind.Spreadsheet => target is DocumentTargetFormat.Pdf
                or DocumentTargetFormat.Csv
                or DocumentTargetFormat.Txt
                or DocumentTargetFormat.Xlsx
                or DocumentTargetFormat.Xls
                or DocumentTargetFormat.Ods
                or DocumentTargetFormat.Html
                or DocumentTargetFormat.Xml,

            // PowerPoint 可通过 SaveAs 导出 PDF。
            // 各版本对 HTML 等其他目标的支持并不一致。
            DocumentKind.Presentation => target is DocumentTargetFormat.Pdf
                or DocumentTargetFormat.Odp
                or DocumentTargetFormat.Pptx
                or DocumentTargetFormat.Ppt
                or DocumentTargetFormat.Rtf,

            _ => false,
        };

    private static bool CanConvertWithLibreOffice(DocumentKind kind, DocumentTargetFormat target)
        => kind switch
        {
            DocumentKind.Text => target is DocumentTargetFormat.Pdf
                or DocumentTargetFormat.Txt
                or DocumentTargetFormat.Html
                or DocumentTargetFormat.Rtf
                or DocumentTargetFormat.Docx
                or DocumentTargetFormat.Odt,

            DocumentKind.Spreadsheet => target is DocumentTargetFormat.Pdf
                or DocumentTargetFormat.Csv
                or DocumentTargetFormat.Html
                or DocumentTargetFormat.Xlsx
                or DocumentTargetFormat.Ods,

            // LibreOffice 的 --convert-to 对演示文稿主要支持 PDF；
            // HTML 导出在近版本里也不稳定，不做承诺
            DocumentKind.Presentation => target is DocumentTargetFormat.Pdf,

            // 图片只能转 PDF
            DocumentKind.Image => target is DocumentTargetFormat.Pdf,

            _ => false,
        };

    /// <summary>
    /// 给出某个源格式在当前环境下**实际可选**的目标格式。
    /// 界面用它来填下拉框 —— 这样用户根本选不到做不到的组合。
    /// </summary>
    /// <param name="converter">转换服务，用于查询本机有哪些引擎。</param>
    /// <param name="sourcePath">源文件。</param>
    public static IReadOnlyList<DocumentTarget> AvailableFor(
        Services.IDocumentConverter converter, string sourcePath)
    {
        var kind = DocumentKinds.Detect(sourcePath);
        if (kind is DocumentKind.Unknown or DocumentKind.Pdf)
        {
            return [];
        }

        var engines = converter.AvailableEngineKindsFor(sourcePath);
        if (engines.Count == 0)
        {
            return [];
        }

        return Catalog.Values
            .Where(target => engines.Any(e => CanConvert(e, kind, target.Format)))
            .ToList();
    }

    /// <summary>
    /// 说明"为什么某个目标格式不可选"，用于界面提示。
    /// </summary>
    public static string ExplainUnavailable(DocumentKind kind, IReadOnlyList<ConverterEngine> engines)
    {
        if (kind == DocumentKind.Pdf)
        {
            return "这已经是 PDF，无需转换。";
        }

        if (kind == DocumentKind.Unknown)
        {
            return "无法识别这个文件的类型。";
        }

        if (engines.Count == 0)
        {
            return "未检测到可用的转换引擎，可安装 LibreOffice 来支持更多格式。";
        }

        // 只有 Office 时，少数格式（如演示文稿转 HTML）仍然没有引擎支持 ——
        // 这是实测出来的能力缺口，如实说明，别让用户以为装了引擎就什么都能转
        if (engines.Contains(ConverterEngine.MicrosoftOffice)
            && !engines.Contains(ConverterEngine.LibreOffice))
        {
            return kind switch
            {
                DocumentKind.Presentation =>
                    "当前只有 Microsoft Office：演示文稿可转 PDF / odp / pptx / ppt / rtf。"
                    + "（PowerPoint 的网页导出已被新版 Office 移除。）",

                _ => "当前只有 Microsoft Office：可转 PDF 与 Office 原生格式。"
                     + "安装 LibreOffice 也可以读取 ODF 系列格式。",
            };
        }

        return "当前引擎不支持把这个文件转成其它格式。";
    }
}
