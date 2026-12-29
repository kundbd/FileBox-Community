using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using UnZipTool.Core.Automation;
using UnZipTool.Core.IO;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.App;

/// <summary>
/// 自动化与多任务调度协调器：
/// 连接调度器、工作流引擎、目录监控器，提供 UI 绑定的集合，并保证干净生命周期退出。
/// </summary>
public sealed class AutomationCoordinator : IDisposable
{
    private static AutomationCoordinator? _instance;
    public static AutomationCoordinator Instance => _instance ?? throw new InvalidOperationException("AutomationCoordinator 尚未初始化。");
    public static bool IsInitialized => _instance != null;

    public CrossModeTaskScheduler Scheduler { get; }
    public WorkflowEngine WorkflowEngine { get; }
    public WorkflowFolderMonitor FolderMonitor { get; }
    public bool HasActiveWork => Scheduler.RunningTaskCount > 0 || AutoExtractRunner.IsRunning;
    public string? ConfigurationError { get; private set; }

    public ObservableCollection<ScheduledTaskItem> ScheduledTasks { get; } = [];
    public ObservableCollection<WorkflowRunRecord> WorkflowRuns { get; } = [];

    public AutomationCoordinator(
        IArchiveService archiveService,
        IArchiveCreateService? createService = null,
        IImageConverter? imageConverter = null,
        IDocumentConverter? documentConverter = null)
    {
        WorkflowEngine = new WorkflowEngine(archiveService, imageConverter, documentConverter);
        Scheduler = new CrossModeTaskScheduler(
            archiveService,
            createService,
            imageConverter,
            documentConverter,
            WorkflowEngine);

        FolderMonitor = new WorkflowFolderMonitor(archiveService);
        try
        {
            var savedOptions = WorkflowStore.LoadOptions();
            if (savedOptions != new WorkflowOptions())
            {
                FolderMonitor.UpdateOptions(savedOptions);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            ConfigurationError = ex.Message;
        }

        Scheduler.TaskAdded += OnTaskAdded;

        // 目录监控事件触发
        FolderMonitor.ClaimReady += OnArchiveReady;

        _instance = this;
    }

    public static AutomationCoordinator GetOrCreate(
        IArchiveService archiveService,
        IArchiveCreateService? createService = null,
        IImageConverter? imageConverter = null,
        IDocumentConverter? documentConverter = null)
    {
        if (_instance != null) return _instance;
        return new AutomationCoordinator(archiveService, createService, imageConverter, documentConverter);
    }

    private void OnTaskAdded(ScheduledTaskItem task)
    {
        RunOnUi(() =>
        {
            if (!ScheduledTasks.Contains(task))
            {
                ScheduledTasks.Insert(0, task);
            }
        });
    }

    private void OnArchiveReady(WorkflowArchiveClaim claim) =>
        EnqueueWorkflowRun(claim.Path, claim.Options, claim);

    public WorkflowRunRecord EnqueueManualWorkflowRun(string archivePath, WorkflowOptions options) =>
        EnqueueWorkflowRun(ArchiveInput.GetFirstVolumePath(archivePath), options, null);

    private WorkflowRunRecord EnqueueWorkflowRun(string archivePath, WorkflowOptions options, WorkflowArchiveClaim? claim)
    {
        var (valid, error) = options.Validate();
        if (!valid) throw new ArgumentException(error);
        var record = WorkflowEngine.CreateRunRecord(archivePath, options, claim?.Source);
        var task = new ScheduledTaskItem(record.RunId, "工作流：" + Path.GetFileName(archivePath),
            new TaskInputSnapshot(ScheduledTaskKind.Workflow, [archivePath], record.TaskSubdirectory), record, options);
        var lastCompletedAttempt = -1;
        task.StateChanged += item =>
        {
            if (item.State is ScheduledTaskState.Queued or ScheduledTaskState.WaitingForLock)
            {
                record.OverallState = item.State;
                record.OverallStateText = item.StateText;
                record.FinishedAt = null;
                record.ErrorMessage = null;
            }
            if (item.State is not (ScheduledTaskState.Succeeded or ScheduledTaskState.Failed or ScheduledTaskState.Canceled)
                || Interlocked.Exchange(ref lastCompletedAttempt, item.RetryCount) == item.RetryCount) return;
            if (item.State is ScheduledTaskState.Failed or ScheduledTaskState.Canceled)
            {
                record.OverallState = item.State;
                record.OverallStateText = item.StateText;
                record.ErrorMessage = item.ErrorMessage;
                record.FinishedAt = item.FinishedAt;
            }
            if (claim is not null) FolderMonitor.Complete(claim, item.State == ScheduledTaskState.Succeeded);
        };
        Scheduler.Enqueue(task);
        RunOnUi(() => WorkflowRuns.Insert(0, record));
        return record;
    }

    private static void RunOnUi(Action action)
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    public void Dispose()
    {
        FolderMonitor.Dispose();
        Scheduler.Dispose();
        if (_instance == this) _instance = null;
    }
}
