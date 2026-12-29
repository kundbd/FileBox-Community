using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.IO;

namespace UnZipTool.App.Models;

/// <summary>批量解压中单个压缩包的处理状态。</summary>
public enum BatchItemState
{
    /// <summary>已加入队列，尚未读取内容。</summary>
    Pending,

    /// <summary>正在读取包内条目（失败会转为 <see cref="Failed"/>）。</summary>
    Scanning,

    /// <summary>已读出条目，等待解压。</summary>
    Ready,

    /// <summary>正在解压。</summary>
    Extracting,

    /// <summary>解压完成。</summary>
    Done,

    /// <summary>失败（损坏 / 加密 / 不支持 / 磁盘错误等）。</summary>
    Failed,

    /// <summary>用户取消（密码框取消 / 解压中途取消）。</summary>
    Cancelled,

    /// <summary>
    /// 目标目录已有内容，按用户选择跳过这一项（**没有写入任何文件**）。
    ///
    /// 与 <see cref="Cancelled"/> 区分：取消是停止整个批次，跳过只影响这一项。
    /// </summary>
    Skipped,
}

/// <summary>
/// 批量解压队列中的一项。
///
/// 之所以在打开阶段就把每个包的条目读出来（<see cref="EntryCount"/>）：
/// · 界面上要显示"共 N 个文件"，用户才知道自己选了多少东西；
/// · **提前暴露问题** —— 损坏或加密的包在解压前就标红，而不是解到一半才失败；
/// </summary>
public sealed partial class BatchArchiveItem : ObservableObject
{
    public BatchArchiveItem(string filePath)
    {
        FilePath = filePath;
        FileName = Path.GetFileName(filePath);

        // 每个包解到自己的「包名_解压后」目录，与单个解压的命名保持一致
        _outputDirectory = BuildDefaultOutputDirectory(filePath);
    }

    /// <summary>压缩包完整路径。</summary>
    public string FilePath { get; }

    /// <summary>压缩包文件名（界面显示用）。</summary>
    public string FileName { get; }

    /// <summary>
    /// 这一项的解压目标目录。
    ///
    /// 默认是包所在目录下的「包名_解压后」，但**用户可以逐项改**：
    /// 20 个包解到同一个盘时，"我想把这一个解到 D 盘"是很自然的需求，
    /// 只允许整批共用一个根目录时用户只能先解一半、改设置、再解另一半。
    ///
    /// 取值规则与整批的「解压到桌面」一致：<b>只有这一个包的目录</b>，
    /// 真实目标是它下面的「包名_解压后」子目录（见 <c>MainViewModel.BatchDestination</c>）。
    /// 空值（用户清空）时回落到默认目录，绝不解到磁盘根或当前工作目录。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private string _outputDirectory;

    /// <summary>默认解压目录（包所在目录下的「包名_解压后」）。</summary>
    public string DefaultOutputDirectory => BuildDefaultOutputDirectory(FilePath);

    /// <summary>本项的输出目录是否已被用户改过（界面据此给出"已自定义"提示）。</summary>
    public bool HasCustomOutputDirectory
        => !string.Equals(OutputDirectory, DefaultOutputDirectory, StringComparison.OrdinalIgnoreCase);

    /// <summary>把输出目录恢复为默认值。</summary>
    public void ResetOutputDirectory() => OutputDirectory = DefaultOutputDirectory;

    /// <summary>
    /// 用户改了目标目录 → 上一次解压记下的真实目录不再对应当前设置。
    ///
    /// 清掉它的两个理由：
    /// · 界面上「打开目录」不该打开一个"和现在设置无关"的旧位置；
    /// · 解压前项的重试会用 <see cref="LastOutputDirectory"/> 覆盖当前设置，
    ///   不清就会"改了目录却还解到旧位置"。
    ///
    /// 已成功（<see cref="BatchItemState.Done"/>）之后不再改动目标目录，
    /// 所以成功项记下的可打开目录不会被这里抹掉。
    /// </summary>
    partial void OnOutputDirectoryChanged(string value)
    {
        if (State != BatchItemState.Done)
        {
            LastOutputDirectory = null;
        }

        OnPropertyChanged(nameof(HasCustomOutputDirectory));
    }

    private static string BuildDefaultOutputDirectory(string filePath)
        => Path.Combine(
            Path.GetDirectoryName(filePath) ?? string.Empty,
            ArchiveInput.GetArchiveBaseName(filePath) + "_解压后");

    /// <summary>
    /// 本项**真实**解压到的目录（每次解压时写入，含"解压到桌面"这类自定义根目录）。
    ///
    /// 不能用 <see cref="OutputDirectory"/> 代替：用户选「解压到桌面」时真实目标是
    /// 桌面下的子目录，用它去"打开目录"会打开一个根本没写过东西的位置。
    /// 解压前的项为 null。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenOutputDirectory))]
    private string? _lastOutputDirectory;

    /// <summary>
    /// 本项成功解压后可交给文件助手使用的会话；未解压 / 失败 / 取消 / 已整理过都是 null。
    /// 移出列表或清空队列会连对象一起丢弃，会话自然失效。
    /// </summary>
    public ExtractionSession? OrganizeSession { get; set; }

    /// <summary>包内文件条目数；未读取时为 0。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private int _entryCount;

    /// <summary>包内所有条目的合计解压后体积。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private long _totalSize;

    /// <summary>当前状态。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    // SummaryText 也依赖 State（失败项显示「—」而不是「0 个文件」），
    // 漏掉这一条会让失败行一直停留在「读取中…」—— 实测踩过。
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private BatchItemState _state = BatchItemState.Pending;

    /// <summary>状态说明文字（失败时为具体原因）。</summary>
    [ObservableProperty]
    private string _detail = "待解压";

    /// <summary>
    /// 状态列显示文字：显式区分待解压 / 成功 / 失败 / 已取消。
    /// 具体错误原因或目标目录在 <see cref="Detail"/> 里，由界面作为 tooltip 显示。
    /// </summary>
    public string StateText => State switch
    {
        BatchItemState.Pending => "待解压",
        BatchItemState.Scanning => "读取中",
        BatchItemState.Ready => "待解压",
        BatchItemState.Extracting => "解压中",
        BatchItemState.Done => "成功",
        BatchItemState.Failed => "失败",
        BatchItemState.Cancelled => "已取消",
        BatchItemState.Skipped => "已跳过",
        _ => string.Empty,
    };

    /// <summary>
    /// 「N 个文件 · 合计 X」；读取中给占位文字，失败给「—」。
    ///
    /// 失败项不显示「0 个文件」：它根本没读出来，写 0 会让人以为"包里是空的"。
    /// </summary>
    public string SummaryText => State switch
    {
        BatchItemState.Failed => "—",
        BatchItemState.Cancelled => "—",
        BatchItemState.Skipped => "—",
        BatchItemState.Pending or BatchItemState.Scanning => "读取中…",
        _ => $"{EntryCount} 个文件 · {FormatSize(TotalSize)}",
    };

    /// <summary>是否处于失败状态（供界面标红）。</summary>
    public bool IsFailed => State == BatchItemState.Failed;

    /// <summary>是否已完成（供界面标绿）。</summary>
    public bool IsDone => State == BatchItemState.Done;

    /// <summary>是否被用户取消。</summary>
    public bool IsCancelled => State == BatchItemState.Cancelled;

    /// <summary>是否因目标已存在而被跳过（没有写入）。</summary>
    public bool IsSkipped => State == BatchItemState.Skipped;

    /// <summary>本项是否正在读取 / 解压（行内动作按钮据此禁用）。</summary>
    public bool IsWorking => State is BatchItemState.Scanning or BatchItemState.Extracting;

    /// <summary>「打开目录」是否可用：已成功且目标目录确实存在。</summary>
    public bool CanOpenOutputDirectory
        => IsDone
           && !string.IsNullOrWhiteSpace(LastOutputDirectory)
           && Directory.Exists(LastOutputDirectory);

    partial void OnStateChanged(BatchItemState value)
    {
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsCancelled));
        OnPropertyChanged(nameof(IsSkipped));
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(CanOpenOutputDirectory));
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F1} KB",
        _ => $"{bytes} B",
    };
}
