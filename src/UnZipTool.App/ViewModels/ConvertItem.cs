using System.ComponentModel;
using System.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.App.ViewModels;

/// <summary>
/// 一个待转换文件的「转换方案」：用哪个引擎、能不能转、不支持时怎么说。
///
/// 之所以在加入队列时就把它算好，而不是等到点「开始转换」再判断：
/// 界面需要在**加入的那一刻**就把不能转的文件标出来并说明原因，
/// 让用户当场就知道（而不是等整批跑完才发现有几个白跑了）。
/// </summary>
/// <param name="CanConvert">当前能否转换。</param>
/// <param name="Engine">将要使用的引擎；不可转时为 <see cref="ConverterEngine.None"/>。</param>
/// <param name="Reason">不可转时的原因（面向用户）。</param>
public sealed record ConversionPlan(bool CanConvert, ConverterEngine Engine, string Reason)
{
    /// <summary>不可转。</summary>
    public static ConversionPlan Blocked(string reason) => new(false, ConverterEngine.None, reason);

    // Reuse the original decision when translating, without probing installed software again.
    private Func<string>? LocalizeReason { get; init; }

    internal static ConversionPlan Blocked(Func<string> reason) =>
        Blocked(reason()) with { LocalizeReason = reason };

    internal ConversionPlan Relocalize() =>
        LocalizeReason is null ? this : this with { Reason = LocalizeReason() };

    /// <summary>可转。</summary>
    public static ConversionPlan Ready(ConverterEngine engine) => new(true, engine, string.Empty);
}

/// <summary>
/// 转换队列中的一项（供界面列表绑定）。
/// </summary>
public sealed class ConvertItem : INotifyPropertyChanged
{
    private ConvertItem(string sourcePath, ConversionPlan plan, string outputName)
    {
        SourcePath = sourcePath;
        Plan = plan;
        FileName = Path.GetFileName(sourcePath);
        OutputName = outputName;
        Kind = DocumentKinds.Detect(sourcePath);
    }

    /// <summary>源文件完整路径。</summary>
    public string SourcePath { get; }

    /// <summary>文件名（列表主文本）。</summary>
    public string FileName { get; }

    /// <summary>将生成的输出文件名（如「报告.pdf」）。</summary>
    public string OutputName { get; private set; }

    /// <summary>保持队列预览与实际选中的目标扩展名一致。</summary>
    public void SetTarget(DocumentTargetFormat target)
    {
        var outputName = Path.GetFileNameWithoutExtension(SourcePath) + DocumentTargets.Extension(target);
        if (OutputName == outputName) return;
        OutputName = outputName;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OutputName)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
    }

    /// <summary>识别出的文档类别。</summary>
    public DocumentKind Kind { get; }

    /// <summary>转换方案。</summary>
    public ConversionPlan Plan { get; private set; }

    /// <summary>类型显示名，如「文字文档」。</summary>
    public string KindText => Localization.Get(DocumentKinds.DisplayName(Kind));

    /// <summary>状态文案：可转时说明用哪个引擎，否则给出原因。</summary>
    public string StatusText => Plan.CanConvert
        ? Localization.T($"将转换为 {OutputName}（{ConvertResult.EngineName(Plan.Engine)}）")
        : Plan.Reason;

    /// <summary>是否可转（供界面着色）。</summary>
    public bool CanConvert => Plan.CanConvert;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>按当前引擎状态构造一项。</summary>
    /// <param name="sourcePath">源文件路径。</param>
    /// <param name="converter">转换服务，用于询问"这个文件能不能转"。</param>
    public static ConvertItem Create(string sourcePath, IDocumentConverter converter)
    {
        var outputName = Path.GetFileNameWithoutExtension(sourcePath) + ".pdf";
        var plan = BuildPlan(sourcePath, converter);

        return new ConvertItem(sourcePath, plan, outputName);
    }

    /// <summary>
    /// 重新计算转换方案。
    /// 引擎可用性可能在运行期变化（用户中途装了 LibreOffice），
    /// 界面在重新检测后调用这里刷新，而不是重建整个队列。
    /// </summary>
    public void RefreshPlan(IDocumentConverter converter)
    {
        Plan = BuildPlan(SourcePath, converter);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Plan)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanConvert)));
    }

    internal void RefreshLocalizedText()
    {
        Plan = Plan.Relocalize();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private static ConversionPlan BuildPlan(
        string sourcePath, IDocumentConverter converter)
    {
        var kind = DocumentKinds.Detect(sourcePath);

        // 已经是 PDF：明确告知无需转换，而不是让它排在队列里等着失败
        if (kind == DocumentKind.Pdf)
        {
            return ConversionPlan.Blocked(() => Localization.Get("已经是 PDF，无需转换"));
        }

        if (ImageFormats.ReadableExtensions.Contains(Path.GetExtension(sourcePath)))
            return ConversionPlan.Blocked(() => Localization.Get("请使用「图片转换」，也可以将多张图片合成 PDF。"));

        if (kind == DocumentKind.Image)
            return ConversionPlan.Blocked(() => Localization.Get("图片转换暂不支持此图片格式。"));

        if (kind == DocumentKind.Unknown)
        {
            return ConversionPlan.Blocked(
                () => Localization.T($"无法识别「{Path.GetExtension(sourcePath)}」是什么类型的文档"));
        }

        if (!converter.IsAvailable)
        {
            return ConversionPlan.Blocked(() => Localization.Get("未检测到可用的转换引擎"));
        }

        // 走一次真实的路由判断，保证"界面说能转"与"实际能转"同源。
        // 用接口上的 TrySelectEngine，而不是强转成 DocumentConverter ——
        // 强转会在注入别的实现（测试替身）时静默失效，退化成"一律说不能转"
        var engine = converter.TrySelectEngine(sourcePath);
        if (engine is null)
        {
            return ConversionPlan.Blocked(
                () => Localization.T($"当前引擎不支持此{Localization.Get(DocumentKinds.DisplayName(kind))}格式，请检查 LibreOffice 是否可用。"));
        }

        return ConversionPlan.Ready(engine.Kind);
    }

    /// <summary>
    /// 这个文件在**当前引擎条件下**实际可选的目标格式。
    /// 界面用它填下拉框，用户根本选不到做不到的组合。
    /// </summary>
    public static IReadOnlyList<DocumentTarget> AvailableTargets(
        IDocumentConverter converter, string sourcePath)
        => DocumentTargets.AvailableFor(converter, sourcePath).Select(LocalizeTarget).ToArray();

    public static DocumentTarget LocalizeTarget(DocumentTarget target)
        => target with
        {
            DisplayName = Localization.Get(target.DisplayName),
            Hint = Localization.Get(target.Hint),
        };
}
