using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Automation;

/// <summary>工作流步骤类型</summary>
public enum WorkflowStepKind
{
    Extract,
    ConvertImages,
    ConvertDocsToPdf,
    SmartOrganize
}

/// <summary>工作流步骤状态</summary>
public enum WorkflowStepState
{
    Pending,
    Running,
    Pausing,
    Paused,
    Succeeded,
    Failed,
    Skipped
}

/// <summary>工作流单个步骤项</summary>
public sealed class WorkflowStepItem(WorkflowStepKind kind, string name)
{
    public WorkflowStepKind Kind { get; } = kind;
    public string Name { get; } = name;
    public WorkflowStepState State { get; set; } = WorkflowStepState.Pending;
    public string StateText { get; set; } = "等待执行";
    public double Progress { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public int RetryCount { get; set; }
}

/// <summary>
/// 自动化工作流配置参数。
/// 注意：绝对不持久化密码（无人值守密码包失败不弹窗）。
/// </summary>
public sealed record WorkflowOptions
{
    public static IReadOnlyList<string> ImageTargets { get; } = ["jpg", "png", "bmp", "tiff", "pdf"];
    public string SourceDirectory { get; init; } = string.Empty;
    public string OutputDirectory { get; init; } = string.Empty;
    public bool EnableExtract { get; init; } = true;
    public bool EnableConvertImages { get; init; } = false;
    public string TargetImageFormat { get; init; } = "jpg";
    public bool EnableConvertDocsToPdf { get; init; } = false;
    public bool EnableSmartOrganize { get; init; } = false;
    public int MaxRetries { get; init; } = 2;
    public int SettleSeconds { get; init; } = 5;
    public long MaxExpandedBytes { get; init; } = 2L * 1024 * 1024 * 1024; // 2 GB 防压缩炸弹

    public (bool IsValid, string? ErrorMessage) Validate()
    {
        if (string.IsNullOrWhiteSpace(SourceDirectory))
        {
            return (false, "请设置监控目录（或源目录）。");
        }

        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            return (false, "请设置输出目标目录。");
        }

        if (!EnableExtract || MaxRetries is < 0 or > 5 || SettleSeconds is < 1 or > 600 || MaxExpandedBytes <= 0)
            return (false, "工作流必须包含解压，重试次数为 0–5，稳定等待为 1–600 秒，安全上限必须大于零。");
        if (!ImageTargets.Contains(TargetImageFormat, StringComparer.OrdinalIgnoreCase)
            && !string.Equals(TargetImageFormat, "jpeg", StringComparison.OrdinalIgnoreCase))
            return (false, "图片目标格式不受支持。");

        try { AutomationFileSafety.ValidateDirectory(SourceDirectory); AutomationFileSafety.ValidateDirectory(OutputDirectory); }
        catch (Exception ex) { return (false, ex.Message); }

        if (OutputLockRegistry.PathsConflict(SourceDirectory, OutputDirectory))
        {
            return (false, "配置错误：监控目录与输出目录不能相同，也不能互为子目录，以防循环触发。");
        }

        return (true, null);
    }
}

/// <summary>
/// 一次工作流运行的真实执行记录。
/// </summary>
public sealed class WorkflowRunRecord
{
    private readonly object _progressLock = new();
    private double _overallProgress;

    public string RunId { get; }
    public string SourceArchivePath { get; }
    public string BaseOutputDirectory { get; }
    public string TaskSubdirectory { get; }
    public List<WorkflowStepItem> Steps { get; } = [];

    public ScheduledTaskState OverallState { get; set; } = ScheduledTaskState.Queued;
    public string OverallStateText { get; set; } = "排队中";
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;
    public DateTimeOffset? FinishedAt { get; set; }
    public string? ErrorMessage { get; set; }
    internal Action<double>? ProgressChanged { get; set; }
    internal Action? BoundaryPaused { get; set; }
    internal CandidateArchive? ClaimedSource { get; init; }
    internal IReadOnlyList<ArchiveEntryInfo> ExtractedEntries { get; set; } = [];
    internal Dictionary<string, string> ExtractedDigests { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, string> ConvertedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public WorkflowRunRecord(string runId, string sourceArchivePath, string baseOutputDirectory, string taskSubdirectory)
    {
        RunId = runId;
        SourceArchivePath = sourceArchivePath;
        BaseOutputDirectory = baseOutputDirectory;
        TaskSubdirectory = taskSubdirectory;
    }

    /// <summary>
    /// 单调递增的总体进度（0.0 ~ 1.0）
    /// </summary>
    public double OverallProgress
    {
        get
        {
            lock (_progressLock) return _overallProgress;
        }
    }

    public void ReportOverallProgress(double value)
    {
        var clamped = Math.Clamp(value, 0.0, 1.0);
        lock (_progressLock)
        {
            if (clamped > _overallProgress)
            {
                _overallProgress = clamped;
            }
        }
        ProgressChanged?.Invoke(OverallProgress);
    }
}
