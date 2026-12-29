using UnZipTool.App.ViewModels;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 转换队列项（<see cref="ConvertItem"/>）的能力标注测试。
///
/// 这一层的价值在于：**把"能不能转"提前告诉用户**，而不是等他点开始才失败。
/// 所以用例的重点是——引擎可用性变化时，标注必须跟着变。
/// </summary>
public class ConvertItemTests
{
    /// <summary>
    /// 可动态切换可用性的假转换器。
    /// 用它来模拟"用户中途装上了 LibreOffice"这个真实场景。
    /// </summary>
    private sealed class SwitchableConverter : IDocumentConverter
    {
        private readonly ConverterEngine _engineKind;
        private bool _available;

        public SwitchableConverter(bool available, ConverterEngine engineKind = ConverterEngine.LibreOffice)
        {
            _available = available;
            _engineKind = engineKind;
        }

        /// <summary>模拟用户装了 / 卸了引擎。</summary>
        public void SetAvailable(bool value) => _available = value;

        public ConverterEngine ActiveEngine => _available ? _engineKind : ConverterEngine.None;

        public IReadOnlyList<ConverterEngine> AvailableEngineKinds =>
            _available ? [_engineKind] : [];

        public bool IsAvailable => _available;

        public string UnavailableReason =>
            _available ? string.Empty : "未检测到 LibreOffice。下载：https://www.libreoffice.org/download/";

        public string CapabilitySummary => _available ? ConvertResult.EngineName(_engineKind) : "当前不可用";

        public IConverterEngine? TrySelectEngine(string sourcePath)
        {
            if (!_available)
            {
                return null;
            }

            // 用假引擎而不是真引擎：真引擎的 IsAvailable 取决于本机装没装，
            // 会让用例结果随环境变化（这正是本用例要避免的）
            return DocumentKinds.CanConvert(_engineKind, sourcePath)
                ? new StubEngine(_engineKind)
                : null;
        }

        public Task<ConvertResult> ConvertAsync(
            ConvertOptions options, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("本用例只验证能力标注，不实际转换");
    }

    /// <summary>只承载"引擎种类"的桩，可用性由外层控制。</summary>
    private sealed class StubEngine : IConverterEngine
    {
        public StubEngine(ConverterEngine kind) => Kind = kind;

        public ConverterEngine Kind { get; }

        public bool IsAvailable => true;

        public string UnavailableReason => string.Empty;

        public Task ConvertAsync(ConvertOptions options, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    [Fact]
    public void 引擎可用时标记为可转并说明用哪个引擎()
    {
        var item = ConvertItem.Create(
            @"C:\x\报告.docx",
            new SwitchableConverter(true, ConverterEngine.MicrosoftOffice));

        Assert.True(item.CanConvert);
        Assert.Equal("报告.pdf", item.OutputName);
        Assert.Contains("报告.pdf", item.StatusText);
        Assert.Contains("Microsoft Office", item.StatusText);
    }

    [Fact]
    public void 引擎可用时ODF格式也可转()
    {
        // LibreOffice 覆盖 ODF，这是它相对 Office 的核心优势
        var item = ConvertItem.Create(@"C:\x\文档.odt", new SwitchableConverter(true));

        Assert.True(item.CanConvert);
    }

    [Fact]
    public void 引擎不可用时给出装什么的指引()
    {
        var item = ConvertItem.Create(@"C:\x\报告.docx", new SwitchableConverter(false));

        Assert.False(item.CanConvert);
        Assert.Contains("转换引擎", item.StatusText);
    }

    [Fact]
    public void 图片在文档转换模式被拦下并引导到图片模式()
    {
        // 图片转换是本机自带能力（Windows 编解码器），零成本、不限量，
        // 而且支持"多张合成一个 PDF"。所以文档转换模式不该接图片。
        //
        // 关键点：**提示不能是"装 LibreOffice 可解决"** —— 那对图片是假信息，
        // 用户会白装一个几百 MB 的软件却依然转不了。
        var converter = new SwitchableConverter(true, ConverterEngine.LibreOffice);
        var item = ConvertItem.Create(@"C:\x\截图.png", converter);

        Assert.False(item.CanConvert);
        Assert.Contains("图片转换", item.StatusText);
        Assert.DoesNotContain("LibreOffice", item.StatusText);
    }

    [Fact]
    public void 图片的引导文案不因引擎不同而变化()
    {
        // 无论本机是 Office 还是 LibreOffice，图片都不该走文档转换 ——
        // 引擎换了也转不了图片，所以文案必须一致
        foreach (var engine in new[] { ConverterEngine.LibreOffice, ConverterEngine.MicrosoftOffice })
        {
            var item = ConvertItem.Create(
                @"C:\x\照片.jpg", new SwitchableConverter(true, engine));

            Assert.False(item.CanConvert);
            Assert.Contains("图片转换", item.StatusText);
        }
    }

    [Fact]
    public void 文档仍可正常转换不受图片规则影响()
    {
        var converter = new SwitchableConverter(true, ConverterEngine.LibreOffice);
        var item = ConvertItem.Create(@"C:\x\报告.docx", converter);

        Assert.True(item.CanConvert);
    }

    [Fact]
    public void PDF被标记为无需转换()
    {
        // 让 PDF 排进队列等着失败是很差的体验，必须提前说清
        var item = ConvertItem.Create(@"C:\x\已有.pdf", new SwitchableConverter(true));

        Assert.False(item.CanConvert);
        Assert.Contains("已经是 PDF", item.StatusText);
    }

    [Fact]
    public void 无法识别的类型说明是哪个扩展名()
    {
        var item = ConvertItem.Create(@"C:\x\压缩包.zip", new SwitchableConverter(true));

        Assert.False(item.CanConvert);
        Assert.Contains(".zip", item.StatusText);
    }

    [Fact]
    public void 识别出文档类别()
    {
        Assert.Equal("文字文档",
            ConvertItem.Create(@"C:\x\a.docx", new SwitchableConverter(true)).KindText);
        Assert.Equal("电子表格",
            ConvertItem.Create(@"C:\x\a.xlsx", new SwitchableConverter(true)).KindText);
        Assert.Equal("图片",
            ConvertItem.Create(@"C:\x\a.png", new SwitchableConverter(true)).KindText);
    }

    // ─────────────────── 引擎状态变化后刷新 ───────────────────

    [Fact]
    public void 装上引擎后刷新即变为可转()
    {
        // 这是「重新检测」按钮的核心行为：不重建队列、不重启程序，
        // 已选文件的可行性要跟着变
        var converter = new SwitchableConverter(false);
        var item = ConvertItem.Create(@"C:\x\报告.docx", converter);
        Assert.False(item.CanConvert);

        converter.SetAvailable(true);
        item.RefreshPlan(converter);

        Assert.True(item.CanConvert);
        Assert.Contains("报告.pdf", item.StatusText);
    }

    [Fact]
    public void 引擎消失后刷新即变为不可转()
    {
        var converter = new SwitchableConverter(true);
        var item = ConvertItem.Create(@"C:\x\报告.docx", converter);
        Assert.True(item.CanConvert);

        converter.SetAvailable(false);
        item.RefreshPlan(converter);

        Assert.False(item.CanConvert);
    }

    [Fact]
    public void 刷新会发出属性变更通知()
    {
        // 界面靠这些通知重绘；不通知的话用户点了"重新检测"看不到任何变化
        var converter = new SwitchableConverter(false);
        var item = ConvertItem.Create(@"C:\x\报告.docx", converter);

        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        converter.SetAvailable(true);
        item.RefreshPlan(converter);

        Assert.Contains(nameof(ConvertItem.StatusText), changed);
        Assert.Contains(nameof(ConvertItem.CanConvert), changed);
    }

    [Fact]
    public void PDF刷新后仍是无需转换()
    {
        var converter = new SwitchableConverter(false);
        var item = ConvertItem.Create(@"C:\x\已有.pdf", converter);

        converter.SetAvailable(true);
        item.RefreshPlan(converter);

        // 装了引擎也不该把 PDF 变成"可转"
        Assert.False(item.CanConvert);
        Assert.Contains("已经是 PDF", item.StatusText);
    }



    [Fact]
    public void 更换目标时同步更新队列文件名和状态()
    {
        var item = ConvertItem.Create("报告.v2.docx", new SwitchableConverter(true));
        var changes = new List<string?>();
        item.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        item.SetTarget(DocumentTargetFormat.Rtf);

        Assert.Equal("报告.v2.rtf", item.OutputName);
        Assert.Contains(item.OutputName, item.StatusText);
        Assert.Contains(nameof(item.OutputName), changes);
        Assert.Contains(nameof(item.StatusText), changes);
    }

    [Theory]
    [InlineData("资源.ico")]
    [InlineData("图像.jxr")]
    [InlineData("文件.wdp")]
    [InlineData("封面.jfif")]
    public void 图片模式独有的输入格式也会正确引导(string source)
    {
        var item = ConvertItem.Create(source, new SwitchableConverter(false));
        Assert.False(item.CanConvert);
        Assert.Contains("图片转换", item.StatusText);
    }
}
