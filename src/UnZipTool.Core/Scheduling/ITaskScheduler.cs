namespace UnZipTool.Core.Scheduling;

/// <summary>
/// 跨模式多任务调度接口。
/// </summary>
public interface ITaskScheduler : IDisposable
{
    int ConcurrencyLimit { get; set; }
    IReadOnlyList<ScheduledTaskItem> Tasks { get; }
    OutputLockRegistry LockRegistry { get; }
    int RunningTaskCount { get; }

    event Action<ScheduledTaskItem>? TaskAdded;
    event Action<ScheduledTaskItem>? TaskUpdated;

    void Enqueue(ScheduledTaskItem task);
    void Cancel(string taskId);
    void RequestPause(string taskId);
    void Resume(string taskId);
    Task RetryAsync(string taskId);
    Task ShutdownAsync(TimeSpan timeout = default);
}
