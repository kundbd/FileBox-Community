namespace UnZipTool.Core.Scheduling;

/// <summary>调度任务类型</summary>
public enum ScheduledTaskKind
{
    Extract,
    Compress,
    ConvertImage,
    ConvertDocument,
    Workflow
}

/// <summary>调度任务生命周期状态</summary>
public enum ScheduledTaskState
{
    Queued,
    WaitingForLock,
    Running,
    Pausing,
    Paused,
    Succeeded,
    Failed,
    Canceled
}

/// <summary>
/// 任务输入快照：创建后只读不可变，保证多任务调度时参数不受外部修改影响。
/// </summary>
public sealed record TaskInputSnapshot(
    ScheduledTaskKind Kind,
    IReadOnlyList<string> SourcePaths,
    string DestinationPath,
    IReadOnlyDictionary<string, string>? Parameters = null);

/// <summary>
/// 暂停控制器：用于在任务或工作流步骤边界安全生效暂停与继续。
/// </summary>
public sealed class TaskPauseController
{
    private readonly object _sync = new();
    private TaskCompletionSource<bool>? _resumeTcs;
    private bool _pauseRequested;

    public bool IsPauseRequested
    {
        get
        {
            lock (_sync) return _pauseRequested;
        }
    }

    public event Action? PauseRequested;
    public event Action? Resumed;

    public void RequestPause()
    {
        lock (_sync)
        {
            if (_pauseRequested) return;
            _pauseRequested = true;
            _resumeTcs ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        PauseRequested?.Invoke();
    }

    public void Resume()
    {
        TaskCompletionSource<bool>? toComplete = null;
        lock (_sync)
        {
            if (!_pauseRequested) return;
            _pauseRequested = false;
            toComplete = _resumeTcs;
            _resumeTcs = null;
        }
        toComplete?.TrySetResult(true);
        Resumed?.Invoke();
    }

    public async Task CheckBoundaryAsync(Action onPaused, CancellationToken cancellationToken = default)
    {
        Task<bool>? waitTask = null;
        lock (_sync)
        {
            if (_pauseRequested)
            {
                _resumeTcs ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                waitTask = _resumeTcs.Task;
            }
        }

        if (waitTask != null)
        {
            onPaused();
            // One canceled waiter must not poison a subsequent pause or retry.
            await waitTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// 调度任务实例项。
/// 保证：独立输入快照、独立取消令牌、单调递增进度、状态与错误信息独立。
/// </summary>
public sealed class ScheduledTaskItem
{
    private readonly object _progressLock = new();
    private double _progress;
    private readonly object _stateLock = new();
    private volatile ScheduledTaskState _state = ScheduledTaskState.Queued;
    private string _stateText = "排队中";

    public string Id { get; }
    public string Name { get; }
    public TaskInputSnapshot Input { get; }
    public CancellationTokenSource CancellationTokenSource { get; private set; } = new();
    private volatile bool _executing;
    public bool IsExecuting { get => _executing; internal set => _executing = value; }
    internal Dictionary<string, string> CompletedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public UnZipTool.Core.Automation.WorkflowRunRecord? WorkflowRun { get; }
    public UnZipTool.Core.Automation.WorkflowOptions? WorkflowOptions { get; }
    public TaskPauseController PauseController { get; } = new();

    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;
    public DateTimeOffset? StartedAt { get; internal set; }
    public DateTimeOffset? FinishedAt { get; internal set; }
    public string? ErrorMessage { get; internal set; }
    public int RetryCount { get; internal set; }

    public event Action<ScheduledTaskItem>? StateChanged;
    public event Action<ScheduledTaskItem, double>? ProgressChanged;

    public ScheduledTaskItem(string id, string name, TaskInputSnapshot input,
        UnZipTool.Core.Automation.WorkflowRunRecord? workflowRun = null,
        UnZipTool.Core.Automation.WorkflowOptions? workflowOptions = null)
    {
        Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N")[..8] : id;
        Name = name;
        WorkflowRun = workflowRun;
        WorkflowOptions = workflowOptions;
        ArgumentNullException.ThrowIfNull(input);
        Input = input with
        {
            SourcePaths = Array.AsReadOnly(input.SourcePaths.ToArray()),
            Parameters = input.Parameters is null ? null :
                new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
                    new Dictionary<string, string>(input.Parameters, StringComparer.Ordinal))
        };
    }

    public ScheduledTaskState State => _state;
    public string StateText { get { lock (_stateLock) return _stateText; } }

    internal bool IsTerminal => State is ScheduledTaskState.Canceled or ScheduledTaskState.Failed or ScheduledTaskState.Succeeded;

    internal void SetActiveState(ScheduledTaskState state, string text)
    {
        lock (_stateLock)
        {
            if (IsTerminal || CancellationTokenSource.IsCancellationRequested ||
                (_state == state && _stateText == text)) return;
            _stateText = text;
            _state = state;
        }
        StateChanged?.Invoke(this);
    }

    // Terminal observers see the final message, error and finish time on their first notification.
    internal void Finish(ScheduledTaskState state, string text, string? error = null)
    {
        lock (_stateLock)
        {
            if (IsTerminal) return;
            ErrorMessage = error;
            FinishedAt = DateTimeOffset.Now;
            _stateText = text;
            _state = state;
        }
        StateChanged?.Invoke(this);
    }

    /// <summary>
    /// 单调进度：范围 0.0 ~ 1.0，保证只增不减。
    /// </summary>
    public double Progress
    {
        get
        {
            lock (_progressLock) return _progress;
        }
    }

    public void ReportProgress(double value)
    {
        double current;
        var clamped = Math.Clamp(value, 0.0, 1.0);
        lock (_progressLock)
        {
            if (clamped > _progress)
            {
                _progress = clamped;
            }
            current = _progress;
        }
        ProgressChanged?.Invoke(this, current);
    }

    public void Cancel()
    {
        var cancellation = CancellationTokenSource;
        if (IsTerminal) return;
        try { cancellation.Cancel(); }
        catch (ObjectDisposedException) { return; }

        lock (_stateLock)
        {
            if (IsTerminal || !ReferenceEquals(cancellation, CancellationTokenSource)) return;
            if (IsExecuting)
            {
                _stateText = "正在取消，等待当前操作收尾。";
            }
            else
            {
                FinishedAt = DateTimeOffset.Now;
                _stateText = "已取消";
                _state = ScheduledTaskState.Canceled;
            }
        }
        StateChanged?.Invoke(this);
    }

    public void RequestPause()
    {
        if (State is not (ScheduledTaskState.Running or ScheduledTaskState.Queued or ScheduledTaskState.WaitingForLock)) return;
        PauseController.RequestPause();
        if (IsExecuting) SetActiveState(ScheduledTaskState.Pausing, "正在暂停，等待当前步骤结束。");
        else SetActiveState(ScheduledTaskState.Paused, "已暂停，尚未开始。");
    }

    public void Resume()
    {
        if (!PauseController.IsPauseRequested || IsTerminal) return;
        PauseController.Resume();
        if (IsExecuting) SetActiveState(ScheduledTaskState.Running, "正在执行。");
        else SetActiveState(ScheduledTaskState.Queued, "排队中。");
    }

    internal void PrepareRetry()
    {
        lock (_stateLock)
        {
            RetryCount++;
            CancellationTokenSource.Dispose();
            CancellationTokenSource = new CancellationTokenSource();
            PauseController.Resume();
            ErrorMessage = null;
            StartedAt = null;
            FinishedAt = null;
            _stateText = "重试排队中。";
            _state = ScheduledTaskState.Queued;
        }
        StateChanged?.Invoke(this);
    }
}
