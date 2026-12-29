using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 文档互转的可行性矩阵测试。
///
/// 这个矩阵是"用户选到做不到的组合"的唯一防线 ——
/// 判断错了，用户会选一个必然失败的目标格式，点开始才报错。
/// 所以每个组合的预期都写成显式断言，而不是只看"没抛异常"。
/// </summary>
public class DocumentTargetsTests
{
    /// <summary>可指定可用引擎的假转换器。</summary>
    private sealed class StubConverter : IDocumentConverter
    {
        public StubConverter(params ConverterEngine[] engines) => AvailableEngineKinds = engines;

        public ConverterEngine ActiveEngine =>
            AvailableEngineKinds.Count > 0 ? AvailableEngineKinds[0] : ConverterEngine.None;

        public IReadOnlyList<ConverterEngine> AvailableEngineKinds { get; }

        public bool IsAvailable => AvailableEngineKinds.Count > 0;

        public string UnavailableReason => IsAvailable ? string.Empty : "无引擎";

        public string CapabilitySummary => string.Join("、", AvailableEngineKinds);

        public IConverterEngine? TrySelectEngine(string sourcePath) => null;

        public Task<ConvertResult> ConvertAsync(
            ConvertOptions options, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    // ─────────────────── LibreOffice 的目标格式 ───────────────────

    [Theory]
    [InlineData(DocumentTargetFormat.Pdf)]
    [InlineData(DocumentTargetFormat.Txt)]
    [InlineData(DocumentTargetFormat.Html)]
    [InlineData(DocumentTargetFormat.Rtf)]
    [InlineData(DocumentTargetFormat.Docx)]
    [InlineData(DocumentTargetFormat.Odt)]
    public void LibreOffice可把文字文档转成多种格式(DocumentTargetFormat target)
    {
        Assert.True(DocumentTargets.CanConvert(
            ConverterEngine.LibreOffice, DocumentKind.Text, target));
    }

    [Theory]
    [InlineData(DocumentTargetFormat.Pdf)]
    [InlineData(DocumentTargetFormat.Csv)]
    [InlineData(DocumentTargetFormat.Html)]
    [InlineData(DocumentTargetFormat.Xlsx)]
    [InlineData(DocumentTargetFormat.Ods)]
    public void LibreOffice可把电子表格转成多种格式(DocumentTargetFormat target)
    {
        Assert.True(DocumentTargets.CanConvert(
            ConverterEngine.LibreOffice, DocumentKind.Spreadsheet, target));
    }

    [Theory]
    [InlineData(DocumentTargetFormat.Txt)]      // 文字→纯文本 合法，表格→纯文本 不合法
    [InlineData(DocumentTargetFormat.Rtf)]      // 文字合法，表格不合法
    [InlineData(DocumentTargetFormat.Xlsx)]     // 表格合法，文字不合法
    [InlineData(DocumentTargetFormat.Ods)]      // 表格合法，文字不合法
    [InlineData(DocumentTargetFormat.Odt)]      // 文字合法，表格不合法
    public void 表与文字的目标格式互不通用(DocumentTargetFormat target)
    {
        // 文字类目标：只有 Text 能用；表格类目标：只有 Spreadsheet 能用。
        // 放开错配的组合等于给用户挖坑 —— 转出来结构全乱
        var forText = DocumentTargets.CanConvert(
            ConverterEngine.LibreOffice, DocumentKind.Text, target);
        var forSheet = DocumentTargets.CanConvert(
            ConverterEngine.LibreOffice, DocumentKind.Spreadsheet, target);

        Assert.NotEqual(forText, forSheet);
    }

    [Fact]
    public void 文字文档不能转CSV()
    {
        // CSV 是表格专用：把一篇文档塞成一行行的逗号分隔文本没有意义
        Assert.False(DocumentTargets.CanConvert(
            ConverterEngine.LibreOffice, DocumentKind.Text, DocumentTargetFormat.Csv));
    }

    [Fact]
    public void 电子表格不能转纯文本或ODT()
    {
        Assert.False(DocumentTargets.CanConvert(
            ConverterEngine.LibreOffice, DocumentKind.Spreadsheet, DocumentTargetFormat.Txt));
        Assert.False(DocumentTargets.CanConvert(
            ConverterEngine.LibreOffice, DocumentKind.Spreadsheet, DocumentTargetFormat.Odt));
    }

    [Fact]
    public void LibreOffice的演示文稿只承诺PDF()
    {
        // 刻意保守：本机装不上 LibreOffice，无法实测它能否把演示文稿转成 HTML。
        // 按"不实测就不承诺"的原则，只列出确定可用的 PDF。
        // 宁可少给一个选项，也不给一个可能失败的选项。
        foreach (var target in Enum.GetValues<DocumentTargetFormat>())
        {
            var expected = target == DocumentTargetFormat.Pdf;
            Assert.Equal(expected, DocumentTargets.CanConvert(
                ConverterEngine.LibreOffice, DocumentKind.Presentation, target));
        }
    }

    [Fact]
    public void 图片只能转PDF()
    {
        foreach (var target in Enum.GetValues<DocumentTargetFormat>())
        {
            var expected = target == DocumentTargetFormat.Pdf;
            Assert.Equal(expected, DocumentTargets.CanConvert(
                ConverterEngine.LibreOffice, DocumentKind.Image, target));
        }
    }

    // ─────────────────── Office 引擎（实测能力） ───────────────────

    [Theory]
    [InlineData(DocumentTargetFormat.Pdf)]
    [InlineData(DocumentTargetFormat.Txt)]
    [InlineData(DocumentTargetFormat.Html)]
    [InlineData(DocumentTargetFormat.Rtf)]
    [InlineData(DocumentTargetFormat.Docx)]
    [InlineData(DocumentTargetFormat.Doc)]
    [InlineData(DocumentTargetFormat.Odt)]
    [InlineData(DocumentTargetFormat.Xml)]
    public void Office可把文字文档转成八种格式(DocumentTargetFormat target)
    {
        // Word 的 SaveAs 适配器不提供 .epub。
        Assert.True(DocumentTargets.CanConvert(
            ConverterEngine.MicrosoftOffice, DocumentKind.Text, target));
    }

    [Theory]
    [InlineData(DocumentTargetFormat.Pdf)]
    [InlineData(DocumentTargetFormat.Csv)]
    [InlineData(DocumentTargetFormat.Txt)]
    [InlineData(DocumentTargetFormat.Xlsx)]
    [InlineData(DocumentTargetFormat.Xls)]
    [InlineData(DocumentTargetFormat.Ods)]
    [InlineData(DocumentTargetFormat.Html)]
    [InlineData(DocumentTargetFormat.Xml)]
    public void Office可把电子表格转成八种格式(DocumentTargetFormat target)
    {
        Assert.True(DocumentTargets.CanConvert(
            ConverterEngine.MicrosoftOffice, DocumentKind.Spreadsheet, target));
    }

    [Theory]
    [InlineData(DocumentTargetFormat.Pdf)]
    [InlineData(DocumentTargetFormat.Odp)]
    [InlineData(DocumentTargetFormat.Pptx)]
    [InlineData(DocumentTargetFormat.Ppt)]
    [InlineData(DocumentTargetFormat.Rtf)]
    public void Office可把演示文稿转成五种格式(DocumentTargetFormat target)
    {
        Assert.True(DocumentTargets.CanConvert(
            ConverterEngine.MicrosoftOffice, DocumentKind.Presentation, target));
    }

    [Fact]
    public void PowerPoint不支持导出网页()
    {
        // 新版 PowerPoint 可能拒绝旧的 HTML 格式号 12/13/14。
        // 这是新版 Office 移除的功能，不是我们没做 —— 所以要从矩阵里排除，
        // 否则用户选了会必然失败
        Assert.False(DocumentTargets.CanConvert(
            ConverterEngine.MicrosoftOffice, DocumentKind.Presentation, DocumentTargetFormat.Html));
    }

    [Fact]
    public void Office不支持文字转表格类格式()
    {
        // 文字文档不能转 CSV / 表格类格式：结构不对应
        Assert.False(DocumentTargets.CanConvert(
            ConverterEngine.MicrosoftOffice, DocumentKind.Text, DocumentTargetFormat.Csv));
        Assert.False(DocumentTargets.CanConvert(
            ConverterEngine.MicrosoftOffice, DocumentKind.Text, DocumentTargetFormat.Xlsx));
    }

    [Fact]
    public void Office不支持电子表格转文字类格式()
    {
        Assert.False(DocumentTargets.CanConvert(
            ConverterEngine.MicrosoftOffice, DocumentKind.Spreadsheet, DocumentTargetFormat.Odt));
        Assert.False(DocumentTargets.CanConvert(
            ConverterEngine.MicrosoftOffice, DocumentKind.Spreadsheet, DocumentTargetFormat.Docx));
    }

    [Fact]
    public void 没有引擎时任何组合都不可行()
    {
        foreach (var kind in new[]
                 {
                     DocumentKind.Text, DocumentKind.Spreadsheet,
                     DocumentKind.Presentation, DocumentKind.Image,
                 })
        {
            foreach (var target in Enum.GetValues<DocumentTargetFormat>())
            {
                Assert.False(DocumentTargets.CanConvert(ConverterEngine.None, kind, target));
            }
        }
    }

    [Fact]
    public void 未知类型与PDF源不产生任何目标()
    {
        foreach (var engine in new[] { ConverterEngine.LibreOffice, ConverterEngine.MicrosoftOffice })
        {
            foreach (var target in Enum.GetValues<DocumentTargetFormat>())
            {
                Assert.False(DocumentTargets.CanConvert(engine, DocumentKind.Unknown, target));
                Assert.False(DocumentTargets.CanConvert(engine, DocumentKind.Pdf, target));
            }
        }
    }

    // ─────────────────── 界面用的可选清单 ───────────────────

    [Fact]
    public void 只装Office时文字文档有八种可选()
    {
        var converter = new StubConverter(ConverterEngine.MicrosoftOffice);
        var available = DocumentTargets.AvailableFor(converter, "报告.docx");

        Assert.Equal(8, available.Count);
        Assert.Contains(available, t => t.Format == DocumentTargetFormat.Pdf);
        Assert.Contains(available, t => t.Format == DocumentTargetFormat.Txt);
        Assert.Contains(available, t => t.Format == DocumentTargetFormat.Odt);
    }

    [Fact]
    public void 只装Office时演示文稿有五种可选且不含网页()
    {
        var converter = new StubConverter(ConverterEngine.MicrosoftOffice);
        var available = DocumentTargets.AvailableFor(converter, "演示.pptx");

        Assert.Equal(5, available.Count);
        Assert.DoesNotContain(available, t => t.Format == DocumentTargetFormat.Html);
        Assert.Contains(available, t => t.Format == DocumentTargetFormat.Odp);
    }

    [Fact]
    public void 装了LibreOffice时文字文档有六种目标()
    {
        var converter = new StubConverter(ConverterEngine.LibreOffice);
        var available = DocumentTargets.AvailableFor(converter, "报告.docx");

        Assert.Equal(6, available.Count);
        Assert.Contains(available, t => t.Format == DocumentTargetFormat.Txt);
        Assert.Contains(available, t => t.Format == DocumentTargetFormat.Odt);
    }

    [Fact]
    public void 两个引擎都装时目标集合不重复()
    {
        // PDF 被两个引擎都支持，清单里只能出现一次
        var converter = new StubConverter(
            ConverterEngine.LibreOffice, ConverterEngine.MicrosoftOffice);
        var available = DocumentTargets.AvailableFor(converter, "报告.docx");

        Assert.Equal(available.Count, available.Select(t => t.Format).Distinct().Count());
    }

    [Fact]
    public void 电子表格的可选目标不含纯文本与Odt()
    {
        var converter = new StubConverter(ConverterEngine.LibreOffice);
        var available = DocumentTargets.AvailableFor(converter, "预算.xlsx");

        Assert.DoesNotContain(available, t => t.Format == DocumentTargetFormat.Txt);
        Assert.DoesNotContain(available, t => t.Format == DocumentTargetFormat.Odt);
        Assert.Contains(available, t => t.Format == DocumentTargetFormat.Csv);
    }

    [Fact]
    public void 无引擎时可选目标为空()
    {
        var converter = new StubConverter();
        Assert.Empty(DocumentTargets.AvailableFor(converter, "报告.docx"));
    }

    [Fact]
    public void PDF与未知类型不产生可选目标()
    {
        var converter = new StubConverter(ConverterEngine.LibreOffice);

        Assert.Empty(DocumentTargets.AvailableFor(converter, "已有.pdf"));
        Assert.Empty(DocumentTargets.AvailableFor(converter, "包.zip"));
    }

    // ─────────────────── 提示文案 ───────────────────

    [Fact]
    public void 只有Office时提示装LibreOffice解锁更多格式()
    {
        var reason = DocumentTargets.ExplainUnavailable(
            DocumentKind.Text, [ConverterEngine.MicrosoftOffice]);

        Assert.Contains("LibreOffice", reason);
        Assert.Contains("PDF", reason);
    }

    [Fact]
    public void 无引擎时提示装引擎()
    {
        var reason = DocumentTargets.ExplainUnavailable(DocumentKind.Text, []);
        Assert.Contains("引擎", reason);
    }

    [Fact]
    public void PDF源被明确说明无需转换()
    {
        var reason = DocumentTargets.ExplainUnavailable(
            DocumentKind.Pdf, [ConverterEngine.LibreOffice]);

        Assert.Contains("已经是 PDF", reason);
    }

    // ─────────────────── 扩展名映射 ───────────────────

    [Theory]
    [InlineData(DocumentTargetFormat.Pdf, ".pdf")]
    [InlineData(DocumentTargetFormat.Txt, ".txt")]
    [InlineData(DocumentTargetFormat.Html, ".html")]
    [InlineData(DocumentTargetFormat.Csv, ".csv")]
    [InlineData(DocumentTargetFormat.Odt, ".odt")]
    public void 扩展名映射正确(DocumentTargetFormat format, string expected)
    {
        Assert.Equal(expected, DocumentTargets.Extension(format));
    }

    [Fact]
    public void 能从扩展名反查目标格式()
    {
        Assert.Equal(DocumentTargetFormat.Pdf, DocumentTargets.FromExtension(".pdf"));
        Assert.Equal(DocumentTargetFormat.Txt, DocumentTargets.FromExtension("txt"));   // 不带点也行
        Assert.Equal(DocumentTargetFormat.Csv, DocumentTargets.FromExtension(".CSV")); // 大小写无关
        Assert.Null(DocumentTargets.FromExtension(".xyz"));
    }

    [Fact]
    public void 每个目标格式都有扩展名与说明()
    {
        foreach (var format in Enum.GetValues<DocumentTargetFormat>())
        {
            var target = DocumentTargets.Get(format);
            Assert.False(string.IsNullOrWhiteSpace(target.Extension));
            Assert.False(string.IsNullOrWhiteSpace(target.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(target.Hint));
        }
    }

    [Fact]
    public void 不把同类别中其他扩展名的目标加入当前清单()
    {
        var both = new StubConverter(ConverterEngine.MicrosoftOffice, ConverterEngine.LibreOffice);
        var office = new StubConverter(ConverterEngine.MicrosoftOffice);
        Assert.Empty(DocumentTargets.AvailableFor(office, "例子.odt"));
        Assert.DoesNotContain(DocumentTargets.AvailableFor(both, "例子.odt"), t => t.Format == DocumentTargetFormat.Doc);
        Assert.DoesNotContain(DocumentTargets.AvailableFor(both, "表格.csv"), t => t.Format == DocumentTargetFormat.Xml);
        Assert.Single(DocumentTargets.AvailableFor(both, "演示.odp"));
    }
}
