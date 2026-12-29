namespace UnZipTool.App.ViewModels;

/// <summary>
/// 输出位置已存在内容时，用户选择的处置方式。
///
/// ## 为什么需要三态而不是"要不要覆盖"的布尔
///
/// 「替换」和「跳过」是两种完全不同的意图：
/// · 替换 —— 明确授权覆盖，继续这一项；
/// · 跳过 —— 保留既有文件，**这一项不写**，但其余项继续；
/// · 取消 —— 连其余项也不做了，停止后续写入。
///
/// 批量场景下把它们合并成布尔，用户就没法表达"这一个不要动、后面继续"。
/// </summary>
public enum OutputConflictDecision
{
    /// <summary>替换 / 继续：允许覆盖同名文件。</summary>
    Replace,

    /// <summary>跳过这一项：不写入，保留既有内容，继续处理其余项。</summary>
    Skip,

    /// <summary>取消：停止后续写入。</summary>
    Cancel,
}

/// <summary>需要确认冲突的目标类型（决定视图侧的问法）。</summary>
public enum OutputConflictKind
{
    /// <summary>具体输出文件已存在同名文件（压缩 / 文档转换 / 图片转换）。</summary>
    ExistingFile,

    /// <summary>
    /// 解压的目标目录里已经有内容。
    ///
    /// 解压无法在不读包的前提下逐文件预判"会不会撞名"，所以只能整体确认：
    /// 继续会替换其中的同名文件。
    /// </summary>
    ExistingDirectoryContent,
}

/// <summary>
/// 一次输出冲突确认请求。
/// </summary>
/// <param name="TargetPath">产生冲突的目标路径（文件或目录）。</param>
/// <param name="Kind">冲突类型，视图据此组织文案。</param>
/// <param name="Operation">操作动词（压缩 / 转换 / 解压），让提示能说清"哪个操作"。</param>
public sealed record OutputConflictRequest(string TargetPath, OutputConflictKind Kind, string Operation)
{
    public IReadOnlyList<string> AffectedVolumes { get; init; } = [];
}

/// <summary>
/// 输出同名冲突的确认入口，由视图注入（与 <see cref="IArchivePasswordProvider"/> 同一套模式）。
///
/// ## 未注入时的默认行为是"不覆盖"
///
/// 没有视图可问的环境（单元测试 / 无界面宿主）里，<see cref="MainViewModel"/> 把
/// 冲突一律按 <see cref="OutputConflictDecision.Skip"/> 处理 —— 宁可少做一次，
/// 也绝不静默覆盖用户已有的文件。需要覆盖的测试必须**显式**注入一个返回
/// <see cref="OutputConflictDecision.Replace"/> 的提供者。
///
/// 声明为 public 是因为它挂在公开的 <c>MainViewModel.OutputConflictProvider</c> 上 ——
/// 公开成员的参数类型不能是 internal（CS0053）。
/// </summary>
public interface IOutputConflictProvider
{
    /// <summary>询问用户如何处置一次输出冲突。</summary>
    OutputConflictDecision RequestDecision(OutputConflictRequest request);
}
