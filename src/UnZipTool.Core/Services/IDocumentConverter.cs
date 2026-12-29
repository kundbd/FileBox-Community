using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 文档格式转换服务抽象。
///
/// 为什么做成抽象 + 多引擎：转换能力**必须依赖外部引擎**（本机既不解析
/// .docx 的排版，也不生成 PDF）。而不同引擎的取舍差别很大：
///
///   · LibreOffice —— 免费、格式覆盖最广，但客户要单独装一个几百 MB 的运行时；
///   · Office COM —— 复用客户已装的 Office，没装的客户直接不可用；
///   · 商业库     —— 可随程序打包，但按开发者授权收费。
///
/// 这个选择属于**产品决策**，不该焊死在代码里。所以这里只定义能力，
/// 具体引擎实现 <see cref="IConverterEngine"/>，由 <see cref="ConverterEngineRegistry"/>
/// 在运行时探测并择优选用。
/// </summary>
public interface IDocumentConverter
{
    /// <summary>当前实际可用的引擎（未找到任何引擎时为 <see cref="ConverterEngine.None"/>）。</summary>
    ConverterEngine ActiveEngine { get; }

    /// <summary>本机全部可用引擎（供可行性矩阵判断"哪些目标格式可选"）。</summary>
    System.Collections.Generic.IReadOnlyList<ConverterEngine> AvailableEngineKinds { get; }

    /// <summary>当前环境是否具备转换能力。</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// 当前环境为什么不可用（面向用户的说明）。
    /// 可用时返回空串。界面直接显示这段文案，所以要说清"装什么、去哪装"。
    /// </summary>
    string UnavailableReason { get; }

    /// <summary>当前引擎能处理的文档类别提示（供界面说明）。</summary>
    string CapabilitySummary { get; }

    /// <summary>仅返回能打开该源文件的可用引擎，避免把同类别的不同扩展名混为一谈。</summary>
    IReadOnlyList<ConverterEngine> AvailableEngineKindsFor(string sourcePath)
        => AvailableEngineKinds.Where(kind => DocumentKinds.CanConvert(kind, sourcePath)).ToArray();

    /// <summary>
    /// 为指定文件挑一个可用引擎（供界面在加入队列时提前标注"能不能转"）。
    /// 返回 <see langword="null"/> 表示当前没有引擎能处理它。
    /// </summary>
    IConverterEngine? TrySelectEngine(string sourcePath);

    /// <summary>
    /// 转换一个文件。输出格式由 <see cref="ConvertOptions.DestinationPath"/> 的扩展名决定。
    /// </summary>
    /// <param name="options">转换参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <exception cref="Exceptions.ArchiveServiceException">
    /// 源文件不存在 / 格式不被当前引擎支持 / 引擎执行失败。
    /// </exception>
    Task<ConvertResult> ConvertAsync(
        ConvertOptions options,
        CancellationToken cancellationToken = default);
}

/// <summary>单个转换引擎的实现契约。</summary>
public interface IConverterEngine
{
    /// <summary>引擎种类。</summary>
    ConverterEngine Kind { get; }

    /// <summary>该引擎在本机是否可用（已安装 + 可执行）。</summary>
    bool IsAvailable { get; }

    /// <summary>不可用时的说明（含安装指引）。</summary>
    string UnavailableReason { get; }

    /// <summary>按文件扩展名和已安装组件判断是否可用。</summary>
    bool SupportsSource(string sourcePath) => IsAvailable && DocumentKinds.CanConvert(Kind, sourcePath);

    /// <summary>执行一次转换。</summary>
    Task ConvertAsync(ConvertOptions options, CancellationToken cancellationToken);
}
