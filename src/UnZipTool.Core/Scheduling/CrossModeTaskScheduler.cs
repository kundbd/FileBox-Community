using System.IO;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Core.Scheduling;

/// <summary>
/// 跨模式多任务并发调度器。
/// 架构原则：
/// 1. 独立可测试，不并发复用 MainViewModel 全局 IsBusy 或单例活动会话；
/// 2. 任务独立快照、取消令牌、单调进度、错误信息与输出锁；
/// 3. 并发度受限（默认 min(2, max(1, CPU-1))，可设置 1..min(4, max(1, CPU-1))）；
/// 4. 支持解压、压缩、图片转换、文档转换、工作流跨模式并发；
/// 6. 关闭生命周期干净退出。
/// </summary>
public sealed class CrossModeTaskScheduler : ITaskScheduler
{
    private readonly IArchiveService _archiveService;
    private readonly IArchiveCreateService? _createService;
    private readonly IImageConverter? _imageConverter;
    private readonly IDocumentConverter? _documentConverter;
    private readonly WorkflowEngine? _workflowEngine;

    private readonly object _sync = new();
    private readonly List<ScheduledTaskItem> _tasks = [];
    private readonly Queue<ScheduledTaskItem> _queue = new();
    private readonly OutputLockRegistry _lockRegistry = new();
    private readonly CancellationTokenSource _schedulerCts = new();

    private readonly Task _dispatch;
    private readonly HashSet<Task> _workers = [];
    private int _concurrencyLimit;
    private int _runningCount;
    private bool _isDisposed;
    private Task? _shutdown;

    public int ConcurrencyLimit
    {
        get { lock (_sync) return _concurrencyLimit; }
        set { lock (_sync) _concurrencyLimit = TaskConcurrencyPolicy.Clamp(value); }
    }

    public IReadOnlyList<ScheduledTaskItem> Tasks
    {
        get
        {
            lock (_sync) return _tasks.ToArray();
        }
    }

    public OutputLockRegistry LockRegistry => _lockRegistry;

    public int RunningTaskCount
    {
        get
        {
            lock (_sync) return _runningCount;
        }
    }

    public event Action<ScheduledTaskItem>? TaskAdded;
    public event Action<ScheduledTaskItem>? TaskUpdated;

    public CrossModeTaskScheduler(
        IArchiveService archiveService,
        IArchiveCreateService? createService = null,
        IImageConverter? imageConverter = null,
        IDocumentConverter? documentConverter = null,
        WorkflowEngine? workflowEngine = null,
        int? concurrencyLimit = null)
    {
        _archiveService = archiveService ?? throw new ArgumentNullException(nameof(archiveService));
        _createService = createService;
        _imageConverter = imageConverter;
        _documentConverter = documentConverter;
        _workflowEngine = workflowEngine;

        var initialLimit = concurrencyLimit.HasValue
            ? TaskConcurrencyPolicy.Clamp(concurrencyLimit.Value)
            : TaskConcurrencyPolicy.DefaultConcurrency;

        _concurrencyLimit = initialLimit;

        // 启动调度派发轮询
        _dispatch = Task.Run(DispatchLoopAsync);
    }

    /// <summary>
    /// 入队新任务。
    /// </summary>
    public void Enqueue(ScheduledTaskItem task)
    {
        ArgumentNullException.ThrowIfNull(task);

        lock (_sync)
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(CrossModeTaskScheduler));
            }

            if (_tasks.Any(t => t.Id == task.Id)) throw new ArgumentException("任务 ID 已存在。");
            if (task.Input.SourcePaths.Count == 0) throw new ArgumentException("任务没有源文件。");
            AutomationFileSafety.ValidatePath(task.Input.DestinationPath);
            foreach (var source in task.Input.SourcePaths) AutomationFileSafety.ValidatePath(source);
            task.StateChanged += t => TaskUpdated?.Invoke(t);
            task.ProgressChanged += (t, _) => TaskUpdated?.Invoke(t);
            _tasks.Add(task);
            _queue.Enqueue(task);
        }

        TaskAdded?.Invoke(task);
    }

    public void Cancel(string taskId)
    {
        ScheduledTaskItem? target;
        lock (_sync)
        {
            target = _tasks.FirstOrDefault(t => t.Id == taskId);
        }
        target?.Cancel();
    }

    public void RequestPause(string taskId)
    {
        ScheduledTaskItem? target;
        lock (_sync)
        {
            target = _tasks.FirstOrDefault(t => t.Id == taskId);
        }
        target?.RequestPause();
    }

    public void Resume(string taskId)
    {
        ScheduledTaskItem? target;
        lock (_sync)
        {
            target = _tasks.FirstOrDefault(t => t.Id == taskId);
        }
        target?.Resume();
    }

    public Task RetryAsync(string taskId)
    {
        lock (_sync)
        {
            if (_isDisposed) throw new ObjectDisposedException(nameof(CrossModeTaskScheduler));
            var target = _tasks.FirstOrDefault(t => t.Id == taskId);
            if (target?.IsExecuting == true) throw new InvalidOperationException("任务正在取消或收尾，请稍后重试。");
            if (target is null || target.State is not (ScheduledTaskState.Failed or ScheduledTaskState.Canceled)) return Task.CompletedTask;
            var maximum = target.WorkflowOptions?.MaxRetries ?? 2;
            if (target.RetryCount >= maximum) throw new InvalidOperationException("已达到本任务重试次数上限。");
            target.PrepareRetry();
            // A canceled item can still have a queue slot if the dispatcher has
            // not polled since cancellation. Reuse that slot on immediate retry.
            if (!_queue.Contains(target)) _queue.Enqueue(target);
        }
        return Task.CompletedTask;
    }

    private async Task DispatchLoopAsync()
    {
        try
        {
            while (!_schedulerCts.IsCancellationRequested)
            {
                lock (_sync)
                {
                    var count = _queue.Count;
                    while (!_isDisposed && _runningCount < _concurrencyLimit && count-- > 0 && _queue.TryDequeue(out var task))
                    {
                        if (task.CancellationTokenSource.IsCancellationRequested) continue;
                        if (task.PauseController.IsPauseRequested) { _queue.Enqueue(task); continue; }
                        if (!_lockRegistry.TryAcquireLock(task.Input.DestinationPath, task.Id, out var held, out _, out _))
                        {
                            task.SetActiveState(ScheduledTaskState.WaitingForLock, "等待输出目录锁。");
                            _queue.Enqueue(task);
                            continue;
                        }
                        _runningCount++;
                        task.IsExecuting = true;
                        var worker = Task.Run(async () =>
                        {
                            try
                            {
                                using (held) await ExecuteTaskAsync(task).ConfigureAwait(false);
                            }
                            catch (Exception ex) { task.Finish(ScheduledTaskState.Failed, "执行失败。", ex.Message); }
                            finally { lock (_sync) { _runningCount--; task.IsExecuting = false; } }
                        });
                        _workers.Add(worker);
                        _ = worker.ContinueWith(completed => { lock (_sync) _workers.Remove(completed); }, TaskScheduler.Default);
                    }
                }
                await Task.Delay(50, _schedulerCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_schedulerCts.IsCancellationRequested) { }
    }

    private async Task ExecuteTaskAsync(ScheduledTaskItem task)
    {
        if (task.State == ScheduledTaskState.Canceled)
        {
            return;
        }

        task.StartedAt = DateTimeOffset.Now;
        task.FinishedAt = null;
        var progress = new InlineProgress(task.ReportProgress);
        try
        {
            await CheckFileBoundary(task, reportRunning: task.Input.Kind != ScheduledTaskKind.Extract).ConfigureAwait(false);
            if (task.Input.Kind is ScheduledTaskKind.ConvertImage or ScheduledTaskKind.ConvertDocument)
            {
                if (task.CompletedFiles.Count == 0)
                    AutomationFileSafety.RequireNewOutput(task.Input.DestinationPath);
                else
                    foreach (var (path, digest) in task.CompletedFiles)
                        AutomationFileSafety.VerifyResult(path, digest, task.CancellationTokenSource.Token);
            }

            switch (task.Input.Kind)
            {
                case ScheduledTaskKind.Extract:
                    await RunExtractAsync(task, progress).ConfigureAwait(false);
                    break;
                case ScheduledTaskKind.Compress:
                    await RunCompressAsync(task, progress).ConfigureAwait(false);
                    break;
                case ScheduledTaskKind.ConvertImage:
                    await RunImageConvertAsync(task, progress).ConfigureAwait(false);
                    break;
                case ScheduledTaskKind.ConvertDocument:
                    await RunDocumentConvertAsync(task, progress).ConfigureAwait(false);
                    break;
                case ScheduledTaskKind.Workflow:
                    await RunWorkflowAsync(task, progress).ConfigureAwait(false);
                    break;
                default:
                    throw new NotSupportedException($"不支持的任务类型: {task.Input.Kind}");
            }

            // Each operation checks cancellation before publishing the final output.
            // A cancellation arriving after its successful return cannot undo that commit.
            task.ReportProgress(1.0);
            task.Finish(ScheduledTaskState.Succeeded, "已完成");
        }
        catch (OperationCanceledException)
        {
            task.Finish(ScheduledTaskState.Canceled, "已取消");
        }
        catch (Exception ex)
        {
            task.Finish(ScheduledTaskState.Failed, "执行失败", ex.Message);
        }
    }

    private async Task RunExtractAsync(ScheduledTaskItem task, IProgress<double> progress)
    {
        var archivePath = task.Input.SourcePaths[0];
        var destDir = task.Input.DestinationPath;
        var password = task.Input.Parameters?.GetValueOrDefault("Password");

        await NewDirectoryExtraction.ExtractCoreAsync(_archiveService, archivePath, destDir,
            password, task.CancellationTokenSource.Token, false,
            new InlineProgress(p => progress.Report(p / 100.0)), null, null,
            () => task.SetActiveState(ScheduledTaskState.Running, "正在执行。")).ConfigureAwait(false);
    }

    private async Task RunCompressAsync(ScheduledTaskItem task, IProgress<double> progress)
    {
        if (_createService == null)
        {
            throw new InvalidOperationException("当前环境未注入打包服务。");
        }

        var formatStr = task.Input.Parameters?.GetValueOrDefault("Format") ?? "Zip";
        if (!Enum.TryParse<ArchiveWriteFormat>(formatStr, true, out var format) || !Enum.IsDefined(format)) throw new ArgumentException("压缩格式不受支持。");

        var levelStr = task.Input.Parameters?.GetValueOrDefault("Level") ?? "Normal";
        if (!Enum.TryParse<ArchiveCompressionLevel>(levelStr, true, out var level) || !Enum.IsDefined(level)) throw new ArgumentException("压缩级别不受支持。");

        var password = task.Input.Parameters?.GetValueOrDefault("Password");

        var options = new ArchiveCreateOptions(
            SourcePaths: task.Input.SourcePaths,
            DestinationPath: task.Input.DestinationPath,
            Format: format,
            Level: level,
            Password: password);

        await NewArchive.CreateAsync(_createService,
            options,
            new InlineProgress(p => progress.Report(p / 100.0)),
            task.CancellationTokenSource.Token).ConfigureAwait(false);
    }

    private async Task RunImageConvertAsync(ScheduledTaskItem task, IProgress<double> progress)
    {
        if (_imageConverter is null) throw new InvalidOperationException("图片转换引擎不可用。");
        var format = (task.Input.Parameters?.GetValueOrDefault("TargetFormat") ?? "jpg").ToLowerInvariant();
        if (format is not ("jpg" or "jpeg" or "png" or "bmp" or "tiff" or "pdf")) throw new ArgumentException("图片目标格式不受支持。");
        var token = task.CancellationTokenSource.Token;
        if (format == "pdf")
        {
            var target = Path.Combine(task.Input.DestinationPath, "merged.pdf");
            if (!task.CompletedFiles.ContainsKey(target))
            {
                foreach (var source in task.Input.SourcePaths) AutomationFileSafety.ValidatePath(source);
                task.CompletedFiles[target] = await AutomationFileSafety.ConvertFileAsync(task.Input.SourcePaths[0], target,
                    temporary => { _imageConverter.MergeToPdf(task.Input.SourcePaths, temporary, token); return Task.CompletedTask; },
                    token, requireNewDirectory: true).ConfigureAwait(false);
            }
            return;
        }
        for (var index = 0; index < task.Input.SourcePaths.Count; index++)
        {
            await CheckFileBoundary(task).ConfigureAwait(false);
            var source = task.Input.SourcePaths[index];
            var target = Path.Combine(task.Input.DestinationPath, index.ToString("D5") + "_" + Path.GetFileName(source) + "." + format);
            if (!task.CompletedFiles.ContainsKey(target))
            {
                task.CompletedFiles[target] = await AutomationFileSafety.ConvertFileAsync(source, target,
                    temporary => { _imageConverter.Convert(new ImageConvertOptions(source, temporary, AutomationFileSafety.ImageFormat(format)), token); return Task.CompletedTask; },
                    token, requireNewDirectory: task.CompletedFiles.Count == 0).ConfigureAwait(false);
            }
            progress.Report((double)(index + 1) / task.Input.SourcePaths.Count);
        }
    }

    private async Task RunDocumentConvertAsync(ScheduledTaskItem task, IProgress<double> progress)
    {
        if (_documentConverter is null || !_documentConverter.IsAvailable)
            throw new InvalidOperationException("文档转换不可用：" + (_documentConverter?.UnavailableReason ?? "未安装文档转换引擎。"));
        for (var index = 0; index < task.Input.SourcePaths.Count; index++)
        {
            await CheckFileBoundary(task).ConfigureAwait(false);
            var source = task.Input.SourcePaths[index];
            var target = Path.Combine(task.Input.DestinationPath, index.ToString("D5") + "_" + Path.GetFileName(source) + ".pdf");
            if (!task.CompletedFiles.ContainsKey(target))
            {
                task.CompletedFiles[target] = await AutomationFileSafety.ConvertFileAsync(source, target,
                    temporary => _documentConverter.ConvertAsync(new ConvertOptions(source, temporary), task.CancellationTokenSource.Token),
                    task.CancellationTokenSource.Token, requireNewDirectory: task.CompletedFiles.Count == 0).ConfigureAwait(false);
            }
            progress.Report((double)(index + 1) / task.Input.SourcePaths.Count);
        }
    }

    private async Task CheckFileBoundary(ScheduledTaskItem task, bool reportRunning = true)
    {
        await task.PauseController.CheckBoundaryAsync(
            () => task.SetActiveState(ScheduledTaskState.Paused, "已在文件边界暂停。"),
            task.CancellationTokenSource.Token).ConfigureAwait(false);
        task.CancellationTokenSource.Token.ThrowIfCancellationRequested();
        if (reportRunning) task.SetActiveState(ScheduledTaskState.Running, "正在执行。");
    }

    private async Task RunWorkflowAsync(ScheduledTaskItem task, IProgress<double> progress)
    {
        if (_workflowEngine is null || task.WorkflowRun is null || task.WorkflowOptions is null)
            throw new InvalidOperationException("任务缺少工作流执行快照。");
        task.WorkflowRun.ProgressChanged = progress.Report;
        task.WorkflowRun.BoundaryPaused = () => task.SetActiveState(ScheduledTaskState.Paused, "已在步骤边界暂停。");
        try
        {
            await _workflowEngine.ExecuteRunAsync(task.WorkflowRun, task.WorkflowOptions,
                task.PauseController, task.CancellationTokenSource.Token).ConfigureAwait(false);
        }
        finally
        {
            task.WorkflowRun.BoundaryPaused = null;
            task.WorkflowRun.ProgressChanged = null;
        }
        if (task.WorkflowRun.OverallState == ScheduledTaskState.Canceled)
            throw new OperationCanceledException(task.CancellationTokenSource.Token);
        if (task.WorkflowRun.OverallState != ScheduledTaskState.Succeeded)
            throw new InvalidOperationException(task.WorkflowRun.ErrorMessage ?? "工作流失败。");
    }

    /// <summary>超时只结束本次等待。后台仍会安全收尾，可再次等待同一个关闭任务。</summary>
    public Task ShutdownAsync(TimeSpan timeout = default)
    {
        if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        Task shutdown;
        lock (_sync)
        {
            if (_shutdown is null)
            {
                _isDisposed = true;
                var pending = _tasks.Where(t => !t.IsTerminal).ToArray();
                _queue.Clear();
                var workers = _workers.ToArray();
                // Cancellation handlers may synchronously notify the monitor or scheduler.
                // Never run those callbacks under the dispatch lock or on the UI thread.
                _shutdown = Task.Run(async () =>
                {
                    _schedulerCts.Cancel();
                    foreach (var item in pending) item.Cancel();
                    await Task.WhenAll(workers.Append(_dispatch)).ConfigureAwait(false);
                    _schedulerCts.Dispose();
                });
            }
            shutdown = _shutdown;
        }
        return timeout > TimeSpan.Zero ? shutdown.WaitAsync(timeout) : shutdown;
    }

    public void Dispose() => ShutdownAsync().GetAwaiter().GetResult();

    internal sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) { if (double.IsFinite(value)) report(value); }
    }
}
