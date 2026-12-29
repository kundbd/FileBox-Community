using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 文档转换层测试。
///
/// 转换本身依赖外部引擎（LibreOffice / Office），无法在单元测试里跑真实转换。
/// 但**引擎探测、类型识别、择优规则、错误分支**全都是纯逻辑，可以完整覆盖——
/// 而这些恰恰是最容易出「界面说能转、点了却失败」的地方。
///
/// 用一个可控的假引擎来验证选择逻辑，不依赖本机装没装任何软件。
/// </summary>
public class DocumentConverterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-document-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    /// <summary>可编程的假引擎：可用性由测试指定，转换行为可注入。</summary>
    private sealed class FakeEngine : IConverterEngine
    {
        public FakeEngine(ConverterEngine kind, bool available, string reason = "未安装")
        {
            Kind = kind;
            IsAvailable = available;
            UnavailableReason = reason;
        }

        public ConverterEngine Kind { get; }

        public bool IsAvailable { get; }

        public string UnavailableReason { get; }

        /// <summary>被调用时的记录，用于断言"到底用了哪个引擎"。</summary>
        public int CallCount { get; private set; }

        /// <summary>设为非空则转换时抛出该异常，用于测试失败传播。</summary>
        public Exception? ThrowOnConvert { get; set; }

        public Task ConvertAsync(ConvertOptions options, CancellationToken cancellationToken)
        {
            CallCount++;

            if (ThrowOnConvert is not null)
            {
                throw ThrowOnConvert;
            }

            // 真实引擎会产出文件；假引擎也产出，好让"输出不存在"的检查通过
            File.WriteAllText(options.DestinationPath, "%PDF-1.4 fake");
            return Task.CompletedTask;
        }
    }

    private string TempFile(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "source content");
        return path;
    }

    // ───────────────────────── 文档类型识别 ─────────────────────────

    [Theory]
    [InlineData("a.docx", DocumentKind.Text)]
    [InlineData("a.DOC", DocumentKind.Text)]
    [InlineData("a.rtf", DocumentKind.Text)]
    [InlineData("a.odt", DocumentKind.Text)]
    [InlineData("a.md", DocumentKind.Text)]
    [InlineData("a.xlsx", DocumentKind.Spreadsheet)]
    [InlineData("a.csv", DocumentKind.Spreadsheet)]
    [InlineData("a.pptx", DocumentKind.Presentation)]
    [InlineData("a.png", DocumentKind.Image)]
    [InlineData("a.pdf", DocumentKind.Pdf)]
    [InlineData("a.zip", DocumentKind.Unknown)]
    [InlineData("noext", DocumentKind.Unknown)]
    public void 按扩展名识别文档类别(string fileName, DocumentKind expected)
    {
        Assert.Equal(expected, DocumentKinds.Detect(fileName));
    }

    [Fact]
    public void 识别不受大小写影响()
    {
        Assert.Equal(DocumentKind.Text, DocumentKinds.Detect(@"C:\x\报告.DOCX"));
        Assert.Equal(DocumentKind.Image, DocumentKinds.Detect(@"C:\x\图.PNG"));
    }

    [Fact]
    public void Office引擎只认微软自家格式()
    {
        // 这是两个引擎最关键的差异：把 .odt 交给 Office COM 必然失败
        // （Office 根本打不开 ODF），判断错了会引导用户走死路
        Assert.True(DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, "报告.docx"));
        Assert.True(DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, "表.xlsx"));
        Assert.True(DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, "片.pptx"));

        Assert.False(DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, "文档.odt"));
        Assert.False(DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, "说明.md"));
        Assert.False(DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, "笔记.txt"));
        Assert.False(DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, "图.png"));
    }

    [Fact]
    public void LibreOffice支持ODF与图片而Office不支持()
    {
        Assert.True(DocumentKinds.CanConvert(ConverterEngine.LibreOffice, "文档.odt"));
        Assert.True(DocumentKinds.CanConvert(ConverterEngine.LibreOffice, "图.png"));
        Assert.True(DocumentKinds.CanConvert(ConverterEngine.LibreOffice, "说明.md"));

        Assert.False(DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, "文档.odt"));
        Assert.False(DocumentKinds.CanConvert(ConverterEngine.MicrosoftOffice, "图.png"));
    }

    [Fact]
    public void PDF不被任何引擎当作可转换输入()
    {
        // PDF 已经是目标格式，转换它没有意义；判断错了会白跑一次引擎
        foreach (var engine in new[] { ConverterEngine.LibreOffice, ConverterEngine.MicrosoftOffice })
        {
            Assert.False(DocumentKinds.CanConvert(engine, "已有.pdf"));
        }
    }

    [Fact]
    public void 无法识别的类型不被任何引擎接受()
    {
        foreach (var engine in new[] { ConverterEngine.LibreOffice, ConverterEngine.MicrosoftOffice })
        {
            Assert.False(DocumentKinds.CanConvert(engine, "包.zip"));
            Assert.False(DocumentKinds.CanConvert(engine, "没有扩展名"));
        }
    }

    [Fact]
    public void 支持的扩展名清单与能力判断同源()
    {
        // 清单是给界面做提示用的，必须与真正的判断一致，
        // 否则会出现"提示里说能转，实际转不了"
        foreach (var engine in new[] { ConverterEngine.LibreOffice, ConverterEngine.MicrosoftOffice })
        {
            foreach (var ext in DocumentKinds.SupportedExtensions(engine))
            {
                Assert.True(
                    DocumentKinds.CanConvert(engine, "x" + ext),
                    $"{engine} 的清单里有 {ext}，但能力判断说不支持");
            }
        }

        // 反向：清单里不该漏掉真正支持的格式
        Assert.Contains(".png", DocumentKinds.SupportedExtensions(ConverterEngine.LibreOffice));
        Assert.DoesNotContain(".png", DocumentKinds.SupportedExtensions(ConverterEngine.MicrosoftOffice));
    }

    // ───────────────────────── 引擎择优 ─────────────────────────

    [Fact]
    public void 微软格式优先交给Office()
    {
        var office = new FakeEngine(ConverterEngine.MicrosoftOffice, available: true);
        var libre = new FakeEngine(ConverterEngine.LibreOffice, available: true);
        var registry = new ConverterEngineRegistry([libre, office]);

        var selected = registry.SelectFor("报告.docx");

        Assert.Same(office, selected);
    }

    [Fact]
    public void 非微软格式交给LibreOffice()
    {
        var office = new FakeEngine(ConverterEngine.MicrosoftOffice, available: true);
        var libre = new FakeEngine(ConverterEngine.LibreOffice, available: true);
        var registry = new ConverterEngineRegistry([office, libre]);

        // .odt 是 ODF，Office 处理不了
        Assert.Same(libre, registry.SelectFor("文档.odt"));
    }

    [Fact]
    public void 只装了Office时微软格式仍可用()
    {
        var office = new FakeEngine(ConverterEngine.MicrosoftOffice, available: true);
        var libre = new FakeEngine(ConverterEngine.LibreOffice, available: false);
        var registry = new ConverterEngineRegistry([libre, office]);

        Assert.Same(office, registry.SelectFor("报告.docx"));
    }

    [Fact]
    public void 只装了Office时ODF格式无可选引擎()
    {
        // 这是必须如实反映的能力边界：没装 LibreOffice 就转不了 .odt
        var office = new FakeEngine(ConverterEngine.MicrosoftOffice, available: true);
        var libre = new FakeEngine(ConverterEngine.LibreOffice, available: false);
        var registry = new ConverterEngineRegistry([libre, office]);

        Assert.Null(registry.SelectFor("文档.odt"));
    }

    [Fact]
    public void 只装了LibreOffice时全部格式都可用()
    {
        var office = new FakeEngine(ConverterEngine.MicrosoftOffice, available: false);
        var libre = new FakeEngine(ConverterEngine.LibreOffice, available: true);
        var registry = new ConverterEngineRegistry([libre, office]);

        Assert.Same(libre, registry.SelectFor("报告.docx"));
        Assert.Same(libre, registry.SelectFor("表格.xlsx"));
        Assert.Same(libre, registry.SelectFor("图片.png"));
    }

    [Fact]
    public void 两个引擎都没有时选择结果为空()
    {
        var registry = new ConverterEngineRegistry(
        [
            new FakeEngine(ConverterEngine.LibreOffice, available: false),
            new FakeEngine(ConverterEngine.MicrosoftOffice, available: false),
        ]);

        Assert.False(registry.HasAnyEngine);
        Assert.Null(registry.SelectFor("报告.docx"));
    }

    [Fact]
    public void PDF与未知类型不选引擎()
    {
        var registry = new ConverterEngineRegistry(
            [new FakeEngine(ConverterEngine.LibreOffice, available: true)]);

        Assert.Null(registry.SelectFor("已有.pdf"));
        Assert.Null(registry.SelectFor("未知.zip"));
    }

    // ───────────────────────── 门面行为 ─────────────────────────

    [Fact]
    public async Task 转换走选中的引擎并回报结果()
    {
        var libre = new FakeEngine(ConverterEngine.LibreOffice, available: true);
        var converter = new DocumentConverter(new ConverterEngineRegistry([libre]));
        var source = TempFile("输入.md");
        var dest = Path.Combine(Path.GetDirectoryName(source)!, "输出.pdf");

        var result = await converter.ConvertAsync(new ConvertOptions(source, dest));

        Assert.Equal(1, libre.CallCount);
        Assert.Equal(ConverterEngine.LibreOffice, result.Engine);
        Assert.Equal(dest, result.DestinationPath);
        Assert.Contains("输出.pdf", result.Describe());
    }

    [Fact]
    public async Task 没有引擎时给出安装指引而不是笼统报错()
    {
        var converter = new DocumentConverter(new ConverterEngineRegistry(
        [
            new FakeEngine(ConverterEngine.LibreOffice, available: false, "未检测到 LibreOffice。"),
            new FakeEngine(ConverterEngine.MicrosoftOffice, available: false, "未检测到 Microsoft Office。"),
        ]));

        var ex = await Assert.ThrowsAsync<ArchiveServiceException>(() =>
            converter.ConvertAsync(new ConvertOptions(TempFile("a.docx"), TempFile("b.pdf"))));

        // 提示里必须包含"装什么"，否则用户不知道下一步做什么
        Assert.Contains("LibreOffice", ex.Message);
        Assert.Contains("Office", ex.Message);
    }

    [Fact]
    public async Task PDF输入被明确拒绝而不是默默失败()
    {
        var converter = new DocumentConverter(new ConverterEngineRegistry(
            [new FakeEngine(ConverterEngine.LibreOffice, available: true)]));

        var ex = await Assert.ThrowsAsync<ArchiveServiceException>(() =>
            converter.ConvertAsync(new ConvertOptions(TempFile("a.pdf"), TempFile("b.pdf"))));

        Assert.Contains("已经是 PDF", ex.Message);
    }

    [Fact]
    public async Task 无法识别的类型提示具体扩展名()
    {
        var converter = new DocumentConverter(new ConverterEngineRegistry(
            [new FakeEngine(ConverterEngine.LibreOffice, available: true)]));

        var ex = await Assert.ThrowsAsync<ArchiveServiceException>(() =>
            converter.ConvertAsync(new ConvertOptions(TempFile("a.zip"), TempFile("b.pdf"))));

        Assert.Contains(".zip", ex.Message);
    }

    [Fact]
    public async Task 引擎不支持该类型时提示装LibreOffice()
    {
        // 只装了 Office，却要转图片：必须说清"装 LibreOffice 能解决"
        var converter = new DocumentConverter(new ConverterEngineRegistry(
        [
            new FakeEngine(ConverterEngine.LibreOffice, available: false),
            new FakeEngine(ConverterEngine.MicrosoftOffice, available: true),
        ]));

        var ex = await Assert.ThrowsAsync<ArchiveServiceException>(() =>
            converter.ConvertAsync(new ConvertOptions(TempFile("图.png"), TempFile("图.pdf"))));

        Assert.Contains("LibreOffice", ex.Message);
    }

    [Fact]
    public async Task 引擎异常原样传播()
    {
        var engine = new FakeEngine(ConverterEngine.LibreOffice, available: true)
        {
            ThrowOnConvert = new ArchiveServiceException("引擎崩了"),
        };
        var converter = new DocumentConverter(new ConverterEngineRegistry([engine]));

        var ex = await Assert.ThrowsAsync<ArchiveServiceException>(() =>
            converter.ConvertAsync(new ConvertOptions(TempFile("a.md"), TempFile("b.pdf"))));

        Assert.Contains("引擎崩了", ex.Message);
    }

    [Fact]
    public void 能力摘要反映本机可用引擎()
    {
        var converter = new DocumentConverter(new ConverterEngineRegistry(
            [new FakeEngine(ConverterEngine.LibreOffice, available: true)]));

        Assert.True(converter.IsAvailable);
        Assert.Contains("LibreOffice", converter.CapabilitySummary);
        Assert.Empty(converter.UnavailableReason);
    }

    [Fact]
    public void 无引擎时能力摘要说不可用()
    {
        var converter = new DocumentConverter(new ConverterEngineRegistry(
            [new FakeEngine(ConverterEngine.LibreOffice, available: false)]));

        Assert.False(converter.IsAvailable);
        Assert.Equal("当前不可用", converter.CapabilitySummary);
    }

    // ───────────────────────── 真实引擎探测（不依赖是否安装） ─────────────────────────

    [Fact]
    public void LibreOffice引擎探测结果与安装状态一致()
    {
        var engine = new LibreOfficeConverterEngine();

        // 本机没装 → 应报告不可用并给出安装指引；装了 → 路径必须真实存在
        if (engine.IsAvailable)
        {
            Assert.NotNull(engine.ExecutablePath);
            Assert.True(File.Exists(engine.ExecutablePath));
        }
        else
        {
            Assert.Contains("LibreOffice", engine.UnavailableReason);
            Assert.Contains("libreoffice.org", engine.UnavailableReason);
        }
    }

    [Fact]
    public void Office引擎探测结果与注册表一致()
    {
        var engine = new MicrosoftOfficeConverterEngine();

        if (engine.IsAvailable)
        {
            // 可用即意味着 ProgID 已注册，不要求必须有可执行路径
            Assert.Equal(ConverterEngine.MicrosoftOffice, engine.Kind);
        }
        else
        {
            Assert.Contains("Office", engine.UnavailableReason);
        }
    }

    [Fact]
    public void 默认注册表包含两个引擎()
    {
        var registry = new ConverterEngineRegistry();

        Assert.Equal(2, registry.AllEngines.Count);
        Assert.Contains(registry.AllEngines, e => e.Kind == ConverterEngine.LibreOffice);
        Assert.Contains(registry.AllEngines, e => e.Kind == ConverterEngine.MicrosoftOffice);
    }

    [Fact]
    public async Task 无法生成的目标不会启动引擎()
    {
        var libre = new FakeEngine(ConverterEngine.LibreOffice, available: true);
        var converter = new DocumentConverter(new ConverterEngineRegistry([libre]));
        await Assert.ThrowsAsync<ArchiveServiceException>(() =>
            converter.ConvertAsync(new ConvertOptions("文字.odt", "文字.xlsx")));
        Assert.Equal(0, libre.CallCount);
    }

    [Fact]
    public async Task 已取消的任务不会启动外部引擎()
    {
        var libre = new FakeEngine(ConverterEngine.LibreOffice, available: true);
        var converter = new DocumentConverter(new ConverterEngineRegistry([libre]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            converter.ConvertAsync(new ConvertOptions("报告.md", "输出.pdf"), new CancellationToken(true)));
        Assert.Equal(0, libre.CallCount);
    }
}
