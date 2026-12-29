using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UnZipTool.App.ViewModels;

/// <summary>
/// 四种处理模式共用的任务类型。
///
/// 解压 / 压缩 / 文档转换 / 图片转换各自有独立的业务表单，但"处理记录"是一份，
/// 用同一个枚举标出这一条是哪种操作，界面不必为每个模式各写一套记录表。
/// </summary>
public enum ProcessingOperation
{
    /// <summary>解压（含批量与仅解压选中）。</summary>
    Extract,

    /// <summary>压缩打包。</summary>
    Compress,

    /// <summary>文档转换。</summary>
    ConvertDocument,

    /// <summary>图片转换（含多张合并 PDF）。</summary>
    ConvertImage,
}

/// <summary>
/// 一条处理记录的状态。
///
/// 与 <see cref="MainViewModel"/> 里界面用的 <c>ExtractionResult</c> 不同：
/// 那个是"一次操作的整体结论"，这里是"单个条目的处置结果"。
/// 二者刻意分开——批量解压里可能一半成功一半失败，
/// 用整体结论去标每一项就会丢掉真实情况。
/// </summary>
public enum ProcessingState
{
    /// <summary>已建记录，尚未开始。</summary>
    Waiting,

    /// <summary>正在处理。</summary>
    Running,

    /// <summary>成功。</summary>
    Success,

    /// <summary>失败（损坏 / 加密 / 磁盘错误 / 转换异常等）。</summary>
    Failed,

    /// <summary>按用户选择跳过（没有写入）。</summary>
    Skipped,

    /// <summary>用户取消（含"未轮到就被取消"）。</summary>
    Cancelled,
}

/// <summary>枚举到中文文案的唯一映射，避免各处各写一份。</summary>
public static class ProcessingText
{
    /// <summary>操作类型的中文名。</summary>
    public static string Of(ProcessingOperation operation) => operation switch
    {
        ProcessingOperation.Extract => "解压",
        ProcessingOperation.Compress => "压缩",
        ProcessingOperation.ConvertDocument => "文档转换",
        ProcessingOperation.ConvertImage => "图片转换",
        _ => "处理",
    };

    /// <summary>状态的中文名。</summary>
    public static string Of(ProcessingState state) => state switch
    {
        ProcessingState.Waiting => "等待",
        ProcessingState.Running => "处理中",
        ProcessingState.Success => "成功",
        ProcessingState.Failed => "失败",
        ProcessingState.Skipped => "跳过",
        ProcessingState.Cancelled => "取消",
        _ => string.Empty,
    };
}

/// <summary>
/// 统一任务管理里的一条处理记录。
///
/// ## 只保留本次运行的信息
///
/// 记录随程序退出消失，**不落盘**；尤其不保存任何密码 ——
/// 加密压缩的密码在"仅重试失败"时必须重新向用户确认（见 <see cref="MainViewModel"/> 的重试流程）。
///
/// ## 结果位置
///
/// <see cref="Destination"/> 是这一项真实写入的位置，成功后界面据此提供
/// 「打开结果位置」。它必须是**真实路径**，不能用"默认推导值"代替：
/// 解压到桌面时默认目录与实际写入位置并不相同。
/// </summary>
public sealed partial class ProcessingRecord : ObservableObject
{
    /// <summary>构造一条记录。</summary>
    /// <param name="operation">操作类型。</param>
    /// <param name="source">来源（压缩包 / 源文件 / 源集合的展示路径）。</param>
    /// <param name="destination">目标位置（成功后的真实输出位置）。</param>
    /// <param name="displayName">列表里显示的名称；为空时取来源的文件名。</param>
    public ProcessingRecord(
        ProcessingOperation operation, string source, string destination, string? displayName = null)
    {
        Operation = operation;
        Source = source;
        Destination = destination;
        var name = displayName ?? Path.GetFileName(source);
        Name = string.IsNullOrWhiteSpace(name) ? source : name;
        CreatedAt = DateTimeOffset.Now;
    }

    /// <summary>操作类型。</summary>
    public ProcessingOperation Operation { get; }

    /// <summary>操作类型文案。</summary>
    public string OperationText => ProcessingText.Of(Operation);

    /// <summary>来源完整路径（详情里显示，便于定位是哪一个包 / 文件）。</summary>
    public string Source { get; }

    /// <summary>列表里显示的名称。</summary>
    public string Name { get; }

    /// <summary>记录创建时间。</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// 结果位置（成功后的真实输出路径）。
    /// 跳过 / 取消时可能仍是一个"本来要写的位置"，界面只在成功且存在时开放打开。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    private string _destination = string.Empty;

    /// <summary>当前状态。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    private ProcessingState _state = ProcessingState.Waiting;

    /// <summary>
    /// 详情：失败原因是**完整原文**，不截断；成功时是结果摘要。
    /// 界面把它放在可滚动详情框里。
    /// </summary>
    [ObservableProperty]
    private string _detail = string.Empty;

    /// <summary>结束时间；未结束为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeText))]
    private DateTimeOffset? _finishedAt;

    /// <summary>状态文案。</summary>
    public string StateText => ProcessingText.Of(State);

    /// <summary>是否失败（供「仅重试失败」与界面标红使用）。</summary>
    public bool IsFailed => State == ProcessingState.Failed;

    /// <summary>
    /// 是否有一个现在就能打开的结果位置。
    ///
    /// 三个条件缺一不可：状态成功、路径非空、路径**此刻确实存在**。
    /// 只看状态会在用户移动 / 删除产物后打开一个不存在的位置。
    /// </summary>
    public bool HasResult
        => State == ProcessingState.Success
           && !string.IsNullOrWhiteSpace(Destination)
           && (File.Exists(Destination) || Directory.Exists(Destination));

    /// <summary>时间列文案：已结束显示结束时间，未结束显示创建时间。</summary>
    public string TimeText => (FinishedAt ?? CreatedAt).ToString("HH:mm:ss");

    /// <summary>
    /// 关联的模式内对象（批量项 / 转换项 / 图片项），仅供"仅重试失败"回查。
    /// 不参与界面显示，也不参与相等性判断。
    /// </summary>
    internal object? Tag { get; init; }
}
