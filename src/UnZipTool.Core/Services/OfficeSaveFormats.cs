using System.Collections.Generic;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// Office COM 的格式号映射表。
///
/// Word 与 Excel 的 PDF 使用各自的固定格式导出枚举，参数顺序不同。
/// 其余项目使用对应应用的 SaveAs 格式号，不能跨应用复用。
/// </summary>
internal static class OfficeSaveFormats
{
    // ── Word：WdSaveFormat ──
    private static readonly Dictionary<DocumentTargetFormat, int> WordFormats = new()
    {
        [DocumentTargetFormat.Pdf] = 17,    // wdFormatPDF
        [DocumentTargetFormat.Txt] = 2,     // wdFormatText
        [DocumentTargetFormat.Rtf] = 6,     // wdFormatRTF
        [DocumentTargetFormat.Html] = 8,    // wdFormatHTML
        [DocumentTargetFormat.Docx] = 16,   // wdFormatDocumentDefault
        [DocumentTargetFormat.Doc] = 0,     // wdFormatDocument
        [DocumentTargetFormat.Odt] = 23,    // wdFormatOpenDocumentText
        [DocumentTargetFormat.Xml] = 11,    // wdFormatXML
    };

    // ── Excel：XlFileFormat ──
    private static readonly Dictionary<DocumentTargetFormat, int> ExcelFormats = new()
    {
        [DocumentTargetFormat.Pdf] = 0,     // xlTypePDF，传给 ExportAsFixedFormat 的第一项
        [DocumentTargetFormat.Csv] = 6,     // xlCSV
        [DocumentTargetFormat.Txt] = 42,    // xlUnicodeText
        [DocumentTargetFormat.Xlsx] = 51,   // xlOpenXMLWorkbook
        [DocumentTargetFormat.Xls] = 56,    // xlExcel8
        [DocumentTargetFormat.Ods] = 60,    // xlOpenDocumentSpreadsheet
        [DocumentTargetFormat.Html] = 44,   // xlHtml
        [DocumentTargetFormat.Xml] = 46,    // xlXMLSpreadsheet
    };

    // ── PowerPoint：PpSaveAsFileType ──
    private static readonly Dictionary<DocumentTargetFormat, int> PowerPointFormats = new()
    {
        [DocumentTargetFormat.Pdf] = 32,    // ppSaveAsPDF
        [DocumentTargetFormat.Odp] = 35,    // ppSaveAsOpenDocumentPresentation
        [DocumentTargetFormat.Pptx] = 24,   // ppSaveAsOpenXMLPresentation
        [DocumentTargetFormat.Ppt] = 1,     // ppSaveAsPresentation
        [DocumentTargetFormat.Rtf] = 6,     // ppSaveAsRTF
    };

    /// <summary>
    /// 查出该应用该目标的格式号；没有映射返回 <see langword="null"/>。
    /// </summary>
    public static int? Resolve(DocumentKind kind, DocumentTargetFormat target)
    {
        var table = TableFor(kind);
        return table is not null && table.TryGetValue(target, out var code) ? code : null;
    }

    /// <summary>
    /// 是否应该用 <c>ExportAsFixedFormat</c> 而不是 <c>SaveAs</c>。
    ///
    /// Word 传入文件名和格式号，Excel 则先传格式号再传文件名。
    /// </summary>
    public static bool UseFixedFormatExport(DocumentKind kind, DocumentTargetFormat target)
        => target == DocumentTargetFormat.Pdf && kind is DocumentKind.Text or DocumentKind.Spreadsheet;

    private static Dictionary<DocumentTargetFormat, int>? TableFor(DocumentKind kind) => kind switch
    {
        DocumentKind.Text => WordFormats,
        DocumentKind.Spreadsheet => ExcelFormats,
        DocumentKind.Presentation => PowerPointFormats,
        _ => null,
    };
}
