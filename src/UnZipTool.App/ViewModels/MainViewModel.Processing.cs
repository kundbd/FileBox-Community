using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;

namespace UnZipTool.App.ViewModels;

/// <summary>
/// 统一任务管理：四种模式共用一套"处理记录 + 仅重试失败"。
///
/// ## 设计要点
///
/// · **本次会话记录**：随新的处理开始重建，不落盘，不保存密码；
/// · **每项独立状态**：等待 / 处理中 / 成功 / 失败 / 跳过 / 取消，
///   批量场景下一半成功一半失败不会被压成一个整体结论；
/// · **仅重试失败**：真正只跑失败项，成功 / 跳过 / 取消项的对象与状态一概不动。
///   重试用的是**记录快照**（发起处理时的来源、目标与参数），
///   所以清空队列或改设置之后重试也不会偷用新参数；
/// · 重试仍然经过密码与输出冲突确认（这些闸门在各模式自己的核心里，
///   这里只负责"只把失败项再送进去一次"）。
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>本次运行的处理记录（四种模式共用一份）。</summary>
    public ObservableCollection<ProcessingRecord> ProcessingRecords { get; } = [];

    /// <summary>当前（或最近一次）处理会话。没有则说明本次运行还没处理过任何东西。</summary>
    private ProcessingRun? _activeRun;

    /// <summary>记录面板标题；没有会话时给一个中性标题。</summary>
    public string ProcessingTitle => _activeRun?.Title ?? "处理记录";

    /// <summary>是否有处理记录（界面据此显示引导语而不是空表）。</summary>
    public bool HasProcessingRecords => ProcessingRecords.Count > 0;

    /// <summary>记录汇总文案（已处理 / 成功 / 失败 / 跳过 / 取消）。</summary>
    public string ProcessingSummary
    {
        get
        {
            if (ProcessingRecords.Count == 0)
            {
                return "本次还没有处理记录。";
            }

            var done = ProcessingRecords.Count(static r => r.State
                is ProcessingState.Success or ProcessingState.Failed
                or ProcessingState.Skipped or ProcessingState.Cancelled);

            return $"已处理 {done}/{ProcessingRecords.Count}"
                   + $" · 成功 {Count(ProcessingState.Success)}"
                   + $" · 失败 {Count(ProcessingState.Failed)}"
                   + $" · 跳过 {Count(ProcessingState.Skipped)}"
                   + $" · 取消 {Count(ProcessingState.Cancelled)}";

            int Count(ProcessingState state) => ProcessingRecords.Count(r => r.State == state);
        }
    }

    /// <summary>
    /// 进度区补充文字：当前处理项 + 已处理 / 总数。
    ///
    /// 进度条本身只有一个百分比，批量处理时用户看不出"现在在弄哪个"。
    /// 这里从同一份记录推导，不额外维护第二套计数。
    /// </summary>
    public string ProcessingProgressText
    {
        get
        {
            if (_activeRun is null || !IsBusy)
            {
                return string.Empty;
            }

            var total = _activeRun.Records.Count;
            var done = _activeRun.Records.Count(static r => r.State
                is ProcessingState.Success or ProcessingState.Failed
                or ProcessingState.Skipped or ProcessingState.Cancelled);
            var current = _activeRun.Records.FirstOrDefault(static r => r.State == ProcessingState.Running);

            return current is null
                ? $"已处理 {done}/{total}"
                : $"已处理 {done}/{total} · 当前：{current.Name}";
        }
    }

    /// <summary>
    /// 「仅重试失败」是否可用：不忙、当前会话提供重试入口、且确实还有失败项。
    /// </summary>
    public bool CanRetryProcessing => !IsBusy
        && _activeRun?.RetryFailed is not null
        && ProcessingRecords.Any(static r => r.State == ProcessingState.Failed);

    /// <summary>
    /// 开启一次新的处理会话：清掉上一轮的记录，换成本次的记录集合。
    ///
    /// 调用方随后用 <see cref="ProcessingRun.Track"/> 建记录，再调
    /// <see cref="PublishProcessing"/> 推到界面集合上。
    /// </summary>
    private ProcessingRun BeginProcessing(ProcessingOperation operation, string title)
    {
        var run = new ProcessingRun(operation, title);
        _activeRun = run;

        // 先清空：新会话的记录会覆盖上一轮的，避免两轮记录混在一起。
        ProcessingRecords.Clear();
        OnPropertyChanged(nameof(ProcessingTitle));
        OnPropertyChanged(nameof(HasProcessingRecords));
        NotifyProcessing();

        return run;
    }

    /// <summary>把会话里的记录推到界面集合（在开始处理前调用一次）。</summary>
    private void PublishProcessing(ProcessingRun run)
    {
        ProcessingRecords.Clear();
        foreach (var record in run.Records)
        {
            ProcessingRecords.Add(record);
        }

        OnPropertyChanged(nameof(ProcessingTitle));
        OnPropertyChanged(nameof(HasProcessingRecords));
        NotifyProcessing();
    }

    /// <summary>更新一条记录的状态 / 详情 / 结果位置（各模式核心的唯一写入口）。</summary>
    private void SetRecordState(
        ProcessingRecord? record, ProcessingState state, string? detail = null, string? destination = null)
    {
        if (record is null)
        {
            return;
        }

        record.State = state;
        if (detail is not null)
        {
            record.Detail = detail;
        }

        if (!string.IsNullOrWhiteSpace(destination))
        {
            record.Destination = destination;
        }

        record.FinishedAt = state is ProcessingState.Success or ProcessingState.Failed
            or ProcessingState.Skipped or ProcessingState.Cancelled
            ? DateTimeOffset.Now
            : null;

        NotifyProcessing();
    }

    /// <summary>
    /// 收尾：把还没结束的记录按整体结论落成终态。
    ///
    /// **成功分支绝不把没轮到的项写成成功** —— 那会造出"看起来做了、实际没做"的记录。
    /// 只有提前中止（冲突 / 取消）才会走到这里，正常完成时每项都已各有终态。
    /// </summary>
    private void FinishProcessing(ExtractionResult result, string message)
    {
        var run = _activeRun;
        if (run is null)
        {
            return;
        }

        foreach (var record in run.Records.Where(static r => r.State
                     is ProcessingState.Waiting or ProcessingState.Running))
        {
            record.State = result switch
            {
                ExtractionResult.Skipped => ProcessingState.Skipped,
                ExtractionResult.Cancelled => ProcessingState.Cancelled,
                ExtractionResult.Success => ProcessingState.Cancelled,
                _ => ProcessingState.Failed,
            };
            record.Detail = result == ExtractionResult.Success ? "未执行（流程提前结束）" : message;
            record.FinishedAt = DateTimeOffset.Now;
        }

        NotifyProcessing();
    }

    /// <summary>
    /// 把失败记录复位为"等待"，返回复位条数。
    /// 成功 / 跳过 / 取消项**不在复位范围内** —— 这正是"只重试失败"的落点。
    /// </summary>
    private static int ResetFailedForRetry(ProcessingRun run)
    {
        var failed = run.Records.Where(static r => r.State == ProcessingState.Failed).ToArray();
        foreach (var record in failed)
        {
            record.State = ProcessingState.Waiting;
            record.Detail = "等待重试";
            record.FinishedAt = null;
        }

        return failed.Length;
    }

    /// <summary>把一批项的记录标成"未处理（已取消）"（批量流程中途停止时用）。</summary>
    private static void MarkRecordsCancelled<T>(ProcessingRun run, IReadOnlyList<T> pending, int fromIndex) where T : notnull
    {
        for (var i = fromIndex; i < pending.Count; i++)
        {
            var record = run.For(pending[i]);
            if (record is not null && record.State is ProcessingState.Waiting or ProcessingState.Running)
            {
                record.State = ProcessingState.Cancelled;
                record.Detail = "未处理（已取消）";
                record.FinishedAt = DateTimeOffset.Now;
            }
        }
    }

    private void NotifyProcessing()
    {
        OnPropertyChanged(nameof(ProcessingSummary));
        OnPropertyChanged(nameof(ProcessingProgressText));
        OnPropertyChanged(nameof(CanRetryProcessing));
        OnPropertyChanged(nameof(HasProcessingRecords));
        RetryProcessingCommand.NotifyCanExecuteChanged();
    }

    /// <summary>「仅重试失败」命令（处理记录窗口的按钮与可能的快捷键都走它）。</summary>
    [RelayCommand(CanExecute = nameof(CanRetryProcessing))]
    private async Task RetryProcessingAsync()
    {
        if (IsBusy || _activeRun?.RetryFailed is not { } retry)
        {
            return;
        }

        if (!ProcessingRecords.Any(static r => r.State == ProcessingState.Failed))
        {
            return;
        }

        await retry();
    }
}

/// <summary>
/// 一次处理会话：本次的记录、以及"只重试失败"的回调。
///
/// <see cref="RetryFailed"/> 由各模式在开始处理时用**当时的参数快照**装配好，
/// 因此重试不读界面上的当前设置，也不会因为队列被清空而失效。
/// </summary>
internal sealed class ProcessingRun
{
    private readonly Dictionary<object, ProcessingRecord> _byItem = new(ReferenceEqualityComparer.Instance);

    internal ProcessingRun(ProcessingOperation operation, string title)
    {
        Operation = operation;
        Title = title;
    }

    /// <summary>本次会话的操作类型。</summary>
    internal ProcessingOperation Operation { get; }

    /// <summary>面板标题（如「批量解压」）。</summary>
    internal string Title { get; }

    /// <summary>本次会话的全部记录，顺序与处理顺序一致。</summary>
    internal List<ProcessingRecord> Records { get; } = [];

    /// <summary>只处理失败项的重试动作；null 表示本次会话不可重试。</summary>
    internal Func<Task>? RetryFailed { get; set; }

    /// <summary>建一条记录并关联模式内的对象。</summary>
    internal ProcessingRecord Track(object item, string source, string destination, string? displayName = null)
    {
        var record = new ProcessingRecord(Operation, source, destination, displayName) { Tag = item };
        Records.Add(record);
        _byItem[item] = record;
        return record;
    }

    /// <summary>取某个模式内对象对应的记录。</summary>
    internal ProcessingRecord? For(object? item)
        => item is not null && _byItem.TryGetValue(item, out var record) ? record : null;
}
