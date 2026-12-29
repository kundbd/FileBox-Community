using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// Office 格式号映射表测试。
///
/// 按 Office 的 WdSaveFormat、XlFileFormat、XlFixedFormatType 与 PpSaveAsFileType 枚举校验。
/// 只检查格式与导出方法选择，真实应用自动化需另做验证。
///
/// 串表是最危险的错误：同一个数字在三个应用里含义不同
/// （Word 的 6 是 RTF，Excel 的 6 是 CSV），一旦弄混就会"转换成功但内容是错的"。
/// </summary>
public class OfficeSaveFormatsTests
{
    private static readonly Type TableType = typeof(MicrosoftOfficeConverterEngine).Assembly
        .GetType("UnZipTool.Core.Services.OfficeSaveFormats")!;

    /// <summary>
    /// 通过反射调用 internal 的 Resolve。
    ///
    /// 不为了测试而把类型改成 public：格式号映射是实现细节，
    /// 暴露成公开 API 反而会让人误以为可以依赖它。测试用反射读即可。
    /// </summary>
    private static int? Resolve(DocumentKind kind, DocumentTargetFormat target)
        => (int?)TableType
            .GetMethod("Resolve", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [kind, target]);

    /// <summary>通过反射调用 internal 的 UseFixedFormatExport。</summary>
    private static bool UseFixedFormatExport(DocumentKind kind, DocumentTargetFormat target)
        => (bool)TableType
            .GetMethod("UseFixedFormatExport",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [kind, target])!;
    /// <summary>通过反射读到映射表以断言形状（表是 internal 的）。</summary>
    private static IReadOnlyDictionary<DocumentTargetFormat, int> TableFor(DocumentKind kind)
    {
        var fieldName = kind switch
        {
            DocumentKind.Text => "WordFormats",
            DocumentKind.Spreadsheet => "ExcelFormats",
            DocumentKind.Presentation => "PowerPointFormats",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var field = TableType.GetField(fieldName,
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        return (IReadOnlyDictionary<DocumentTargetFormat, int>)field.GetValue(null)!;
    }

    [Theory]
    [InlineData(DocumentKind.Text, DocumentTargetFormat.Pdf, 17)]
    [InlineData(DocumentKind.Text, DocumentTargetFormat.Txt, 2)]
    [InlineData(DocumentKind.Text, DocumentTargetFormat.Rtf, 6)]
    [InlineData(DocumentKind.Text, DocumentTargetFormat.Docx, 16)]
    [InlineData(DocumentKind.Text, DocumentTargetFormat.Doc, 0)]
    [InlineData(DocumentKind.Text, DocumentTargetFormat.Odt, 23)]
    [InlineData(DocumentKind.Text, DocumentTargetFormat.Html, 8)]
    [InlineData(DocumentKind.Text, DocumentTargetFormat.Xml, 11)]
    public void Word格式号与官方枚举一致(DocumentKind kind, DocumentTargetFormat target, int expected)
        => Assert.Equal(expected, Resolve(kind, target));

    [Theory]
    [InlineData(DocumentTargetFormat.Pdf, 0)]
    [InlineData(DocumentTargetFormat.Csv, 6)]
    [InlineData(DocumentTargetFormat.Txt, 42)]
    [InlineData(DocumentTargetFormat.Xlsx, 51)]
    [InlineData(DocumentTargetFormat.Xls, 56)]
    [InlineData(DocumentTargetFormat.Ods, 60)]
    [InlineData(DocumentTargetFormat.Html, 44)]
    [InlineData(DocumentTargetFormat.Xml, 46)]
    public void Excel格式号与官方枚举一致(DocumentTargetFormat target, int expected)
        => Assert.Equal(expected, Resolve(DocumentKind.Spreadsheet, target));

    [Theory]
    [InlineData(DocumentTargetFormat.Pdf, 32)]
    [InlineData(DocumentTargetFormat.Odp, 35)]
    [InlineData(DocumentTargetFormat.Pptx, 24)]
    [InlineData(DocumentTargetFormat.Ppt, 1)]
    [InlineData(DocumentTargetFormat.Rtf, 6)]
    public void PowerPoint格式号与官方枚举一致(DocumentTargetFormat target, int expected)
        => Assert.Equal(expected, Resolve(DocumentKind.Presentation, target));

    [Fact]
    public void 同一个数字在Word与Excel里含义不同()
    {
        // 这是"必须三张表"的直接证据：6 在 Word 里是 RTF，在 Excel 里是 CSV。
        // 如果哪天有人把三张表合并成一张，这条断言会立刻失败
        var wordRtf = Resolve(DocumentKind.Text, DocumentTargetFormat.Rtf);
        var excelCsv = Resolve(DocumentKind.Spreadsheet, DocumentTargetFormat.Csv);

        Assert.Equal(6, wordRtf);
        Assert.Equal(6, excelCsv);
        Assert.Null(Resolve(DocumentKind.Text, DocumentTargetFormat.Csv));
        Assert.Null(Resolve(DocumentKind.Spreadsheet, DocumentTargetFormat.Rtf));
    }

    [Fact]
    public void 映射表与可行性矩阵一致()
    {
        // 矩阵说"可以"但表里没有格式号 → 运行时会报错。
        // 这类不一致只能靠这条断言挡住
        foreach (var kind in new[]
                 {
                     DocumentKind.Text, DocumentKind.Spreadsheet, DocumentKind.Presentation,
                 })
        {
            foreach (var target in Enum.GetValues<DocumentTargetFormat>())
            {
                var matrixSaysOk = DocumentTargets.CanConvert(
                    ConverterEngine.MicrosoftOffice, kind, target);
                var hasCode = Resolve(kind, target) is not null;

                Assert.Equal(matrixSaysOk, hasCode);
            }
        }
    }

    [Fact]
    public void 映射表里没有多余项()
    {
        // 反向检查：表里有格式号但矩阵说不可以的，会造成"偷偷能转"的错觉
        foreach (var kind in new[]
                 {
                     DocumentKind.Text, DocumentKind.Spreadsheet, DocumentKind.Presentation,
                 })
        {
            foreach (var target in TableFor(kind).Keys)
            {
                Assert.True(
                    DocumentTargets.CanConvert(ConverterEngine.MicrosoftOffice, kind, target),
                    $"{kind} 的表里有 {target}，但矩阵说不行");
            }
        }
    }

    [Fact]
    public void 图片与未知类型没有Office映射()
    {
        Assert.Null(Resolve(DocumentKind.Image, DocumentTargetFormat.Pdf));
        Assert.Null(Resolve(DocumentKind.Unknown, DocumentTargetFormat.Pdf));
        Assert.Null(Resolve(DocumentKind.Pdf, DocumentTargetFormat.Pdf));
    }

    [Fact]
    public void Word与Excel的PDF用ExportAsFixedFormat()
    {
        Assert.True(UseFixedFormatExport(
            DocumentKind.Text, DocumentTargetFormat.Pdf));

        Assert.True(UseFixedFormatExport(
            DocumentKind.Spreadsheet, DocumentTargetFormat.Pdf));
        Assert.False(UseFixedFormatExport(
            DocumentKind.Presentation, DocumentTargetFormat.Pdf));

        // 非 PDF 一律 SaveAs
        Assert.False(UseFixedFormatExport(
            DocumentKind.Text, DocumentTargetFormat.Txt));
    }

    [Fact]
    public void PowerPoint的HTML不在映射表里()
    {
        // 实测被新版 Office 移除，所以矩阵和表都不该有它
        Assert.Null(Resolve(
            DocumentKind.Presentation, DocumentTargetFormat.Html));
    }

    [Fact]
    public void Word的EPUB不作为目标格式()
    {
        // 实测 Word 存 .epub 报"数值超出范围"，所以它不该出现在目标格式清单里。
        // （EPUB 从来不是枚举成员，这条断言防止以后有人"顺手加上"）
        Assert.DoesNotContain("Epub", Enum.GetNames<DocumentTargetFormat>());
    }

    // 用普通 .NET 对象记录后期绑定的调用，独立测试参数次序，不启动用户的 Office 应用。
    private sealed class OfficeCallRecorder
    {
        public string Method { get; private set; } = "";
        public object[] Arguments { get; private set; } = [];
        public object Open(string file, object a, object b, object c)
        {
            Method = "Open";
            Arguments = [file, a, b, c];
            return this;
        }
        public object Open(string file, object a, object b)
        {
            Method = "Open";
            Arguments = [file, a, b];
            return this;
        }
        public void SaveAs(string file, int code)
        {
            Method = "SaveAs";
            Arguments = [file, code];
        }
        public void ExportAsFixedFormat(object first, object second)
        {
            Method = "ExportAsFixedFormat";
            Arguments = [first, second];
        }
    }

    private static object? Call(string name, params object[] parameters)
        => typeof(MicrosoftOfficeConverterEngine)
            .GetMethod(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, parameters);

    [Fact]
    public void 只读打开并禁止Excel更新外部链接()
    {
        var recorder = new OfficeCallRecorder();
        Call("OpenReadOnly", recorder, DocumentKind.Text, "a.docx");
        Assert.Equal(new object[] { "a.docx", false, true, false }, recorder.Arguments);
        Call("OpenReadOnly", recorder, DocumentKind.Spreadsheet, "b.xlsx");
        Assert.Equal(new object[] { "b.xlsx", 0, true }, recorder.Arguments);
        Call("OpenReadOnly", recorder, DocumentKind.Presentation, "c.pptx");
        Assert.Equal(new object[] { "c.pptx", -1, 0, 0 }, recorder.Arguments);
    }

    [Fact]
    public void 三种应用的PDF导出使用正确的调用顺序()
    {
        var recorder = new OfficeCallRecorder();
        Call("SaveDocument", recorder, DocumentKind.Text, "word.pdf", DocumentTargetFormat.Pdf);
        Assert.Equal("ExportAsFixedFormat", recorder.Method);
        Assert.Equal(new object[] { "word.pdf", 17 }, recorder.Arguments);
        Call("SaveDocument", recorder, DocumentKind.Spreadsheet, "excel.pdf", DocumentTargetFormat.Pdf);
        Assert.Equal("ExportAsFixedFormat", recorder.Method);
        Assert.Equal(new object[] { 0, "excel.pdf" }, recorder.Arguments);
        Call("SaveDocument", recorder, DocumentKind.Presentation, "ppt.pdf", DocumentTargetFormat.Pdf);
        Assert.Equal("SaveAs", recorder.Method);
        Assert.Equal(new object[] { "ppt.pdf", 32 }, recorder.Arguments);
    }

    [Fact]
    public void 不接管可见或含文档的Office会话()
    {
        Assert.False((bool)Call("IsEmptyAndHidden", new { Visible = true }, new { Count = 0 })!);
        Assert.False((bool)Call("IsEmptyAndHidden", new { Visible = false }, new { Count = 1 })!);
        Assert.False((bool)Call("IsEmptyAndHidden", new object(), new object())!);
        Assert.True((bool)Call("IsEmptyAndHidden", new { Visible = false }, new { Count = 0 })!);
    }
}
