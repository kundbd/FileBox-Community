using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UnZipTool.App.Models;

namespace UnZipTool.App.ViewModels;

/// <summary>
/// 批量队列控制：**暂停 / 继续**（只在两个包之间生效）与**等待项调序**（上移 / 下移）。
///
/// ## 为什么单独一个 partial 文件
///
/// 主文件已经很长，而这两件事都只服务批量队列、与解压流程的耦合点只有一处
/// （解压循环每处理完一个包就等一次闸门，见 <c>ExtractBatchItemsAsync</c>）。
/// 把状态与判定集中在这里，主循环里只留一行"要不要等"的调用。
///
/// ## 暂停的语义（按路线图第 6 项）
///
/// · **只在两个包之间生效**：正在解压的那一个不会被中断，它会先解完；
///   暂停只是让"下一个包"不要开始，所以不会留下写了一半的结果；
/// · **可取消**：暂停期间点「取消」会立刻唤醒等待（取消令牌顺带解除闸门），
///   还没轮到的项按「已取消」收尾，行为与没有暂停时完全一致；
/// · **结束即重置**：整批跑完（成功 / 失败 / 跳过 / 取消）后暂停状态归零，
///   不会把上一次的暂停带给下一次解压。
///
/// ## 调序的语义
///
/// · 只改 <see cref="MainViewModel.BatchItems"/> 里的先后（**不碰磁盘**）；
/// · **正在运行的那一项不能被重排**：它已经在解压了，换位置只会让界面与事实不符；
///   队列里只要还有读取 / 解压中的项，就整体拒绝调序（避免"界面顺序 ≠ 实际顺序"）；
/// · 解压循环持有的目标快照与队列是同一批对象，而每轮按**当前下标**取下一项，
///   所以把等待项往前挪，真的会先解它（不是只动了个显示顺序）。
/// </summary>
public sealed partial class MainViewModel
{
    // ───────────────────────── 暂停 / 继续 ─────────────────────────

    /// <summary>
    /// 暂停闸门。null = 没有处于暂停；非 null 时解压循环会等它完成。
    ///
    /// 用**一次性 TaskCompletionSource** 而不是 SemaphoreSlim 计数：
    /// 用户连点暂停 / 继续不该把信号累积起来，留到下一次解压时莫名跳过等待。
    /// 每次暂停新建一个，继续或取消时把它完成并置回 null。
    /// </summary>
    private TaskCompletionSource? _batchQueuePauseGate;

    /// <summary>正在跑的解压流程层数（本类是单线程 UI 上下文，不需要额外加锁）。</summary>
    private int _batchQueueActiveRuns;
    private List<BatchArchiveItem>? _batchExecutionOrder;
    private int _batchNextIndex;

    /// <summary>队列是否处于暂停（界面据此把按钮切成「继续」）。</summary>
    public bool IsBatchPaused => _batchQueuePauseGate is not null;

    /// <summary>是否有一批解压正在跑（决定暂停 / 继续按钮是否可用）。</summary>
    public bool IsBatchRunActive => _batchQueueActiveRuns > 0;

    /// <summary>
    /// 批量队列现在是否可改动（调序 / 改输出目录 / 移出列表的前提）。
    ///
    /// 与 <see cref="MainViewModel.CanBatchOrganize"/> 的区别：这里**不看批量模式** ——
    /// 它绑在队列表格里的控件上，只有在批量模式下才可能被求值。
    /// </summary>
    public bool IsBatchEditable => !IsBusy || IsBatchRunActive && IsBatchPaused && !HasRunningBatchItem;

    /// <summary>暂停按钮是否可用：正在跑、且还没暂停。</summary>
    public bool CanPauseBatchQueue => IsBatchRunActive && !IsBatchPaused;

    /// <summary>继续按钮是否可用：正在跑、且确实暂停着。</summary>
    public bool CanResumeBatchQueue => IsBatchRunActive && IsBatchPaused;

    /// <summary>
    /// 暂停批量队列：**当前正在解压的包会先解完**，只拦住下一个包的开始。
    ///
    /// 没有在跑的批量解压时不做任何事 —— 按钮本来就是灰的，这里再兜一层，
    /// 避免命令被快捷键之类的入口直接调用后产生"暂停了但没人看"的僵尸状态。
    /// </summary>
    public void PauseBatchQueue()
    {
        if (!IsBatchRunActive || IsBatchPaused)
        {
            return;
        }

        _batchQueuePauseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // 明确写清楚"正在解压的会先完成"，否则用户会以为点了暂停就立刻停下来
        StatusText = "已暂停批量队列：当前正在解压的压缩包会先完成，之后不再开始新的包。点「继续」恢复。";
        NotifyBatchQueueState();
    }

    /// <summary>继续：解除暂停，解压循环从下一个等待项接着跑。</summary>
    public void ResumeBatchQueue()
    {
        if (!IsBatchPaused)
        {
            return;
        }

        ReleaseBatchQueuePauseGate();

        if (IsBatchRunActive)
        {
            StatusText = "已继续：从下一个压缩包接着解压。";
        }

        NotifyBatchQueueState();
    }

    /// <summary>
    /// 解压循环在每个包开始前调用的等待点。
    ///
    /// 没暂停时是一次已完成的任务（没有额外等待）；
    /// 暂停时挂在这里等，直到继续（正常返回）或取消
    /// （抛 <see cref="OperationCanceledException"/>，由循环的 finally 重置暂停状态）。
    /// </summary>
    private Task WaitWhileBatchQueuePausedAsync(CancellationToken cancellationToken)
    {
        var gate = _batchQueuePauseGate;

        if (gate is null)
        {
            return Task.CompletedTask;
        }

        // 暂停期间用户取消：立刻唤醒，让取消按原有路径收尾（而不是"等用户点继续才响应取消"）
        return gate.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// 一批解压开始时的入账（结束时必须配对调用 <see cref="ExitBatchExtractRun"/>）。
    ///
    /// 用计数而不是布尔：将来若出现嵌套流程（某一项内部再触发一次解压），
    /// 内层结束不会把外层的暂停状态一起清掉。
    /// </summary>
    private void EnterBatchExtractRun()
    {
        _batchQueueActiveRuns++;
        NotifyBatchQueueState();
    }

    /// <summary>退出一次批量解压；计数归零时把暂停状态重置（"结束重置"的落点）。</summary>
    private void ExitBatchExtractRun()
    {
        _batchQueueActiveRuns = Math.Max(0, _batchQueueActiveRuns - 1);
        _batchExecutionOrder = null; _batchNextIndex = 0;

        if (_batchQueueActiveRuns == 0 && IsBatchPaused)
        {
            // 不清状态栏：紧接着的成功 / 取消汇总会立刻覆盖它
            ReleaseBatchQueuePauseGate();
        }

        NotifyBatchQueueState();
    }

    /// <summary>完成并清掉暂停闸门（不触发通知，由调用方统一通知）。</summary>
    private void ReleaseBatchQueuePauseGate()
    {
        var gate = _batchQueuePauseGate;
        _batchQueuePauseGate = null;

        // TrySetResult：闸门可能已经被取消路径完成过，重复完成会抛异常
        gate?.TrySetResult();
    }

    // ───────────────────────── 等待项调序 ─────────────────────────

    /// <summary>
    /// 队列里有没有正在读取 / 解压的项。
    ///
    /// 有的话一律不允许调序：正在解压的那一项自己换位置会与事实不符，
    /// 把别的项挪到它前后也会让"界面顺序"与"正在跑的顺序"看起来不一致。
    /// </summary>
    private bool HasRunningBatchItem => BatchItems.Any(static item => item.IsWorking);

    /// <summary>
    /// 表格里当前选中的那一项，由视图在 SelectionChanged 时写回。
    ///
    /// 与 <see cref="MainViewModel.SelectionCount"/> 同一套做法：**"选中了哪一行"是 DataGrid 的状态**，
    /// ViewModel 拿不到，只能由视图镜像进来。
    ///
    /// 有了它，标题栏的上移 / 下移按钮就能把"选中的是不是还能挪"绑在同一个 DataContext 上，
    /// 不必在 XAML 里用 ElementName 或代理对象绕一圈。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveSelectedBatchItemUp))]
    [NotifyPropertyChangedFor(nameof(CanMoveSelectedBatchItemDown))]
    private BatchArchiveItem? _selectedBatchItem;

    /// <summary>标题栏「上移」是否可用（选中项存在且还能往前挪）。</summary>
    public bool CanMoveSelectedBatchItemUp => CanMoveBatchItemUp(SelectedBatchItem);

    /// <summary>标题栏「下移」是否可用（选中项存在且还能往后挪）。</summary>
    public bool CanMoveSelectedBatchItemDown => CanMoveBatchItemDown(SelectedBatchItem);

    /// <summary>某一项能不能往前挪（供界面禁用按钮，判定只此一处）。</summary>
    public bool CanMoveBatchItemUp(BatchArchiveItem? item) => CanMoveBatchItem(item, -1);

    /// <summary>某一项能不能往后挪。</summary>
    public bool CanMoveBatchItemDown(BatchArchiveItem? item) => CanMoveBatchItem(item, 1);

    private bool CanMoveBatchItem(BatchArchiveItem? item, int offset)
    {
        if (!IsBatchEditable || item is null || HasRunningBatchItem || !BatchItems.Contains(item))
        {
            return false;
        }

        var index = BatchItems.IndexOf(item);
        var target = index + offset;

        if (index < 0 || target < 0 || target >= BatchItems.Count) return false;
        if (_batchExecutionOrder is null) return !item.IsWorking;
        return _batchExecutionOrder.IndexOf(item) >= _batchNextIndex &&
            _batchExecutionOrder.IndexOf(BatchItems[target]) >= _batchNextIndex;
    }

    /// <summary>
    /// 把某一项往前挪一位（**只改队列顺序，不碰磁盘**）。
    ///
    /// 返回是否真的挪动了；被拒绝时状态栏给出具体原因，用户才知道按钮为什么是灰的。
    /// </summary>
    public bool MoveBatchArchiveUp(BatchArchiveItem item) => MoveBatchArchive(item, -1, "上移");

    /// <summary>把某一项往后挪一位（见 <see cref="MoveBatchArchiveUp"/>）。</summary>
    public bool MoveBatchArchiveDown(BatchArchiveItem item) => MoveBatchArchive(item, 1, "下移");

    private bool MoveBatchArchive(BatchArchiveItem item, int offset, string action)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!IsBatchEditable)
        {
            StatusText = Localization.T($"正在读取或解压，暂时不能{action}。");
            return false;
        }

        if (!BatchItems.Contains(item))
        {
            return false;
        }

        if (HasRunningBatchItem)
        {
            StatusText = "有项目正在读取或解压，暂时不能调整顺序；等这一项结束后再调。";
            return false;
        }

        var index = BatchItems.IndexOf(item);
        var target = index + offset;

        if (!CanMoveBatchItem(item, offset))
        {
            // 已经在队首 / 队尾：不是错误，只是没什么可挪的
            return false;
        }

        // Move 只改行位置，不重建列表：各项对象、状态与选中都不受影响
        if (_batchExecutionOrder is not null)
        {
            var a = _batchExecutionOrder.IndexOf(item); var b = _batchExecutionOrder.IndexOf(BatchItems[target]);
            (_batchExecutionOrder[a], _batchExecutionOrder[b]) = (_batchExecutionOrder[b], _batchExecutionOrder[a]);
        }
        BatchItems.Move(index, target);

        StatusText = Localization.T($"已把「{item.FileName}」{action}；只调整队列顺序，不影响已完成的项。");

        // 位置变了，"还能不能继续挪"随之改变；集合本身没变（Move 不是 Add/Remove），
        // 所以派生属性与按钮可用性要在这里补一次通知。
        NotifyBatchQueueState();
        return true;
    }

    // ───────────────────────── 命令与通知 ─────────────────────────

    /// <summary>「暂停」命令（批量队列标题栏）。</summary>
    [RelayCommand(CanExecute = nameof(CanPauseBatchQueue))]
    private void PauseBatch() => PauseBatchQueue();

    /// <summary>「继续」命令（批量队列标题栏）。</summary>
    [RelayCommand(CanExecute = nameof(CanResumeBatchQueue))]
    private void ResumeBatch() => ResumeBatchQueue();

    /// <summary>「上移」命令（标题栏 / 右键菜单共用）。</summary>
    [RelayCommand(CanExecute = nameof(CanMoveBatchItemUp))]
    private void MoveBatchUp(BatchArchiveItem? item) => MoveBatchArchiveUp(item!);

    /// <summary>「下移」命令（标题栏 / 右键菜单共用）。</summary>
    [RelayCommand(CanExecute = nameof(CanMoveBatchItemDown))]
    private void MoveBatchDown(BatchArchiveItem? item) => MoveBatchArchiveDown(item!);

    /// <summary>
    /// 把队列控制相关的派生属性与命令可用性一次性通知出去。
    /// </summary>
    private void NotifyBatchQueueState()
    {
        OnPropertyChanged(nameof(IsBatchPaused));
        OnPropertyChanged(nameof(IsBatchRunActive));
        OnPropertyChanged(nameof(IsBatchEditable));
        OnPropertyChanged(nameof(CanPauseBatchQueue));
        OnPropertyChanged(nameof(CanResumeBatchQueue));
        OnPropertyChanged(nameof(CanMoveSelectedBatchItemUp));
        OnPropertyChanged(nameof(CanMoveSelectedBatchItemDown));

        PauseBatchCommand.NotifyCanExecuteChanged();
        ResumeBatchCommand.NotifyCanExecuteChanged();
        MoveBatchUpCommand.NotifyCanExecuteChanged();
        MoveBatchDownCommand.NotifyCanExecuteChanged();
    }
}
