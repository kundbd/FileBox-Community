using System.IO;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Organizing;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.Core.Automation;

/// <summary>
/// 自动化工作流执行引擎。
/// 流程：手动/监控触发 => 稳定/去重 => 解压 => 可选图片转换 => 可选文档转PDF => 可选智能分类整理。
/// 保证：步骤顺序依赖、失败阻断后续、有限重试不重跑已成功步骤、输出唯一子目录、安全防护与密码包无弹窗处理。
/// </summary>
public sealed class WorkflowEngine
{
    private readonly IArchiveService _archiveService;
    private readonly IImageConverter? _imageConverter;
    private readonly IDocumentConverter? _documentConverter;

    public WorkflowEngine(
        IArchiveService archiveService,
        IImageConverter? imageConverter = null,
        IDocumentConverter? documentConverter = null)
    {
        _archiveService = archiveService ?? throw new ArgumentNullException(nameof(archiveService));
        _imageConverter = imageConverter;
        _documentConverter = documentConverter;
    }

    /// <summary>
    /// 为给定的压缩包生成唯一的任务子输出目录（避免覆盖和冲突）。
    /// </summary>
    public static string GenerateTaskSubdirectory(string baseOutputDir, string archivePath)
    {
        var rawName = Path.GetFileNameWithoutExtension(archivePath);
        if (string.IsNullOrWhiteSpace(rawName)) rawName = "archive";
        var safeName = string.Join("_", rawName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        var timeStamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var randSuffix = Guid.NewGuid().ToString("N");
        var subDirName = $"{safeName}_{timeStamp}_{randSuffix}";
        return Path.Combine(baseOutputDir, subDirName);
    }

    /// <summary>
    /// 初始化一次工作流运行记录及步骤清单。
    /// </summary>
    public static WorkflowRunRecord CreateRunRecord(string archivePath, WorkflowOptions options,
        CandidateArchive? claimedSource = null)
    {
        if (claimedSource is not null && !string.Equals(archivePath, claimedSource.Path, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("工作流源文件与监控记录不一致。");
        var subDir = GenerateTaskSubdirectory(options.OutputDirectory, archivePath);
        var record = new WorkflowRunRecord(
            runId: Guid.NewGuid().ToString("N"),
            sourceArchivePath: archivePath,
            baseOutputDirectory: options.OutputDirectory,
            taskSubdirectory: subDir) { ClaimedSource = claimedSource };

        if (options.EnableExtract)
        {
            record.Steps.Add(new WorkflowStepItem(WorkflowStepKind.Extract, "解压压缩包"));
        }
        if (options.EnableConvertImages)
        {
            record.Steps.Add(new WorkflowStepItem(WorkflowStepKind.ConvertImages, "图片格式转换"));
        }
        if (options.EnableConvertDocsToPdf)
        {
            record.Steps.Add(new WorkflowStepItem(WorkflowStepKind.ConvertDocsToPdf, "文档转 PDF"));
        }
        if (options.EnableSmartOrganize)
        {
            record.Steps.Add(new WorkflowStepItem(WorkflowStepKind.SmartOrganize, "智能分类整理"));
        }

        return record;
    }

    /// <summary>
    /// 执行整套工作流（或重试未完成步骤）。
    /// </summary>
    public async Task ExecuteRunAsync(
        WorkflowRunRecord record,
        WorkflowOptions options,
        TaskPauseController pauseController,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(pauseController);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ExecuteStepsAsync(record, options, pauseController, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            record.OverallState = ScheduledTaskState.Canceled;
            record.OverallStateText = "工作流已取消";
            record.ErrorMessage = null;
            foreach (var step in record.Steps.Where(step =>
                step.State is WorkflowStepState.Pending or WorkflowStepState.Running or WorkflowStepState.Paused))
            {
                step.State = WorkflowStepState.Pending;
                step.StateText = "已取消";
                if (step.StartedAt.HasValue) step.FinishedAt = DateTimeOffset.Now;
            }
            throw;
        }
        finally
        {
            record.FinishedAt = DateTimeOffset.Now;
        }
    }

    private async Task ExecuteStepsAsync(WorkflowRunRecord record, WorkflowOptions options,
        TaskPauseController pauseController, CancellationToken cancellationToken)
    {
        var (isValid, configError) = options.Validate();
        if (!isValid)
        {
            record.OverallState = ScheduledTaskState.Failed;
            record.OverallStateText = "配置不合法";
            record.ErrorMessage = configError;
            return;
        }

        record.OverallState = ScheduledTaskState.Running;
        record.ErrorMessage = null;
        record.FinishedAt = null;
        record.OverallStateText = "正在执行工作流...";

        // 只有完成解压的工作流可以在原结果上继续后续步骤。
        try
        {
            AutomationFileSafety.ValidatePath(record.SourceArchivePath);
            AutomationFileSafety.ValidatePath(record.TaskSubdirectory);
            if (!record.Steps.Any(step => step.Kind == WorkflowStepKind.Extract && step.State == WorkflowStepState.Succeeded))
            {
                AutomationFileSafety.RequireNewOutput(record.TaskSubdirectory);
            }
            else if (!Directory.Exists(record.TaskSubdirectory))
            {
                throw new DirectoryNotFoundException("上次解压的结果不存在，请重新运行工作流。");
            }
            else
            {
                if (!record.Steps.Any(s => s.Kind == WorkflowStepKind.SmartOrganize && s.State == WorkflowStepState.Succeeded))
                    foreach (var (name, digest) in record.ExtractedDigests)
                        AutomationFileSafety.VerifyResult(ArchivePathGuard.Prepare(record.TaskSubdirectory, name, null),
                            digest, cancellationToken);
                foreach (var (path, digest) in record.ConvertedFiles)
                    AutomationFileSafety.VerifyResult(path, digest, cancellationToken);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            record.OverallState = ScheduledTaskState.Failed;
            record.OverallStateText = "检查输出目录失败";
            record.ErrorMessage = ex.Message;
            return;
        }

        var totalSteps = record.Steps.Count;
        if (totalSteps == 0)
        {
            record.OverallState = ScheduledTaskState.Succeeded;
            record.OverallStateText = "无执行步骤";
            record.ReportOverallProgress(1.0);
            return;
        }

        var hasFailure = false;

        for (var stepIndex = 0; stepIndex < totalSteps; stepIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var step = record.Steps[stepIndex];

            // 如果此前步骤已成功（例如在重试模式下），绝不重跑已成功步骤！
            if (step.State == WorkflowStepState.Succeeded)
            {
                continue;
            }

            // 如果前序步骤发生了失败，后续步骤一律跳过，绝对不继续执行
            if (hasFailure)
            {
                step.State = WorkflowStepState.Skipped;
                step.StateText = "前置步骤失败，已跳过";
                continue;
            }

            // 步骤边界暂停检查
            await pauseController.CheckBoundaryAsync(() =>
            {
                step.State = WorkflowStepState.Paused;
                step.StateText = "已在步骤边界暂停";
                record.OverallState = ScheduledTaskState.Paused;
                record.OverallStateText = "工作流已在步骤边界暂停";
                record.BoundaryPaused?.Invoke();
            }, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            record.OverallState = ScheduledTaskState.Running;
            record.OverallStateText = $"正在执行：{step.Name}";
            if (step.StartedAt.HasValue) step.RetryCount++;
            step.ErrorMessage = null;
            step.FinishedAt = null;
            step.Progress = 0;
            step.State = WorkflowStepState.Running;
            step.StateText = "正在执行...";
            step.StartedAt = DateTimeOffset.Now;

            try
            {
                var currentStepIndex = stepIndex;
                var stepProgress = new CrossModeTaskScheduler.InlineProgress(p =>
                {
                    step.Progress = p;
                    var baseProgress = (double)currentStepIndex / totalSteps;
                    var slice = 1.0 / totalSteps;
                    record.ReportOverallProgress(baseProgress + slice * p);
                });

                switch (step.Kind)
                {
                    case WorkflowStepKind.Extract:
                        await ExecuteExtractStepAsync(record, options, stepProgress, cancellationToken).ConfigureAwait(false);
                        break;

                    case WorkflowStepKind.ConvertImages:
                        await ExecuteImageConvertStepAsync(record, options, stepProgress, cancellationToken).ConfigureAwait(false);
                        break;

                    case WorkflowStepKind.ConvertDocsToPdf:
                        await ExecuteDocConvertStepAsync(record, options, stepProgress, cancellationToken).ConfigureAwait(false);
                        break;

                    case WorkflowStepKind.SmartOrganize:
                        await ExecuteSmartOrganizeStepAsync(record, options, stepProgress, cancellationToken).ConfigureAwait(false);
                        break;

                    default:
                        throw new NotSupportedException($"不支持的工作流步骤类型：{step.Kind}");
                }

                step.State = WorkflowStepState.Succeeded;
                step.StateText = "已完成";
                step.Progress = 1.0;
                step.FinishedAt = DateTimeOffset.Now;
                record.ReportOverallProgress((double)(stepIndex + 1) / totalSteps);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                hasFailure = true;
                step.State = WorkflowStepState.Failed;
                step.ErrorMessage = ex.Message;
                step.StateText = "执行失败";
                step.FinishedAt = DateTimeOffset.Now;

                record.OverallState = ScheduledTaskState.Failed;
                record.OverallStateText = $"步骤失败：{step.Name}";
                record.ErrorMessage = ex.Message;
            }
        }

        if (!hasFailure)
        {
            record.OverallState = ScheduledTaskState.Succeeded;
            record.OverallStateText = "工作流执行完成";
            record.ReportOverallProgress(1.0);
        }
    }

    private async Task ExecuteExtractStepAsync(
        WorkflowRunRecord record,
        WorkflowOptions options,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(record.SourceArchivePath))
        {
            throw new FileNotFoundException($"源压缩包不存在：{record.SourceArchivePath}");
        }

        if (!_archiveService.IsSupportedFile(record.SourceArchivePath))
        {
            throw new UnsupportedFormatException(record.SourceArchivePath);
        }

        // ① 检查展开后体积（防压缩炸弹）与密码需求预检
        using var limits = ArchiveReadLimits.Begin(options.MaxExpandedBytes, cancellationToken);
        var source = record.ClaimedSource ?? CandidateArchive.Inspect(record.SourceArchivePath, cancellationToken)
            ?? throw new IOException("请选择压缩包的第一卷。");
        using var stable = source.OpenStable(cancellationToken);
        IReadOnlyList<ArchiveEntryInfo> entries;
        try
        {
            entries = _archiveService.OpenArchive(record.SourceArchivePath, password: null);
        }
        catch (ArchiveExpansionLimitException ex)
        {
            throw new InvalidOperationException("压缩包展开体积超过了工作流安全上限，已中止。", ex);
        }
        catch (ArchiveEncryptedException)
        {
            // 无人值守密码包：绝不弹窗，直接明确失败并记录日志
            throw new InvalidOperationException("无人值守解压失败：压缩包受密码保护，工作流未配置密码且无人值守模式不弹出交互提示。");
        }
        catch (CorruptedArchiveException ex)
        {
            throw new CorruptedArchiveException(record.SourceArchivePath, ex);
        }

        long totalExpandedBytes = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsEncrypted)
            {
                throw new InvalidOperationException("无人值守解压失败：压缩包包含加密条目，工作流未配置密码且无人值守模式不弹出交互提示。");
            }
            if (entry.Size < 0) throw new IOException("压缩包展开尺寸无效。");
            totalExpandedBytes = checked(totalExpandedBytes + entry.Size);
        }

        if (options.MaxExpandedBytes > 0 && totalExpandedBytes > options.MaxExpandedBytes)
        {
            throw new InvalidOperationException(
                $"压缩包展开体积预估为 {totalExpandedBytes / (1024.0 * 1024.0):F1} MB，超过了工作流安全上限 {options.MaxExpandedBytes / (1024.0 * 1024.0):F1} MB，已中止。");
        }

        // ② 解压到唯一任务子目录，保留原有路径安全与炸弹防御
        try
        {
            var digests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            await NewDirectoryExtraction.ExtractCoreAsync(_archiveService,
                record.SourceArchivePath, record.TaskSubdirectory, null, cancellationToken, false,
                new CrossModeTaskScheduler.InlineProgress(p => progress.Report(p / 100.0)), source, staging =>
                {
                    // Capture the original contents before users can change the published directory.
                    if (record.Steps.Count == 1) return;
                    foreach (var entry in entries)
                    {
                        var path = ArchivePathGuard.Prepare(staging, entry.FileName, null);
                        digests.Add(entry.FileName, AutomationFileSafety.FileDigest(path, cancellationToken));
                    }
                })
                .ConfigureAwait(false);
            record.ExtractedEntries = entries.ToArray();
            foreach (var (name, digest) in digests) record.ExtractedDigests[name] = digest;
        }
        catch (ArchiveExpansionLimitException ex)
        {
            throw new InvalidOperationException("压缩包展开体积超过了工作流安全上限，已中止。", ex);
        }
        catch (ArchiveEncryptedException)
        {
            throw new InvalidOperationException("无人值守解压失败：压缩包受密码保护，工作流未配置密码且无人值守模式不弹出交互提示。");
        }
    }

    private async Task ExecuteImageConvertStepAsync(
        WorkflowRunRecord record,
        WorkflowOptions options,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        if (_imageConverter == null)
        {
            throw new InvalidOperationException("当前环境未注册图片转换引擎。");
        }

        var imageFiles = WorkflowInputs(record, ImageFormats.ReadableExtensions, cancellationToken);

        if (imageFiles.Count == 0)
        {
            progress.Report(1.0);
            return;
        }

        var targetExt = options.TargetImageFormat.TrimStart('.').ToLowerInvariant();
        var isPdfTarget = targetExt == "pdf";

        if (isPdfTarget)
        {
            var targetPdfPath = Path.Combine(record.TaskSubdirectory, "converted", "images", "merged.pdf");
            AutomationFileSafety.RequireNewOutput(targetPdfPath);
            foreach (var source in imageFiles) AutomationFileSafety.ValidatePath(source);
            record.ConvertedFiles[targetPdfPath] = await AutomationFileSafety.ConvertFileAsync(imageFiles[0], targetPdfPath,
                temporary => { _imageConverter.MergeToPdf(imageFiles, temporary, cancellationToken); return Task.CompletedTask; }, cancellationToken).ConfigureAwait(false);
            progress.Report(1.0);
            return;
        }

        for (var i = 0; i < imageFiles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var imgPath = imageFiles[i];

            if (!_imageConverter.CanRead(imgPath))
            {
                continue;
            }

            var destPath = Path.Combine(record.TaskSubdirectory, "converted", "images", Path.GetRelativePath(record.TaskSubdirectory, imgPath) + "." + targetExt);
            if (!record.ConvertedFiles.ContainsKey(destPath))
            {
                AutomationFileSafety.ValidatePath(imgPath);
                AutomationFileSafety.RequireNewOutput(destPath);
                record.ConvertedFiles[destPath] = await AutomationFileSafety.ConvertFileAsync(imgPath, destPath,
                    temporary => { _imageConverter.Convert(new ImageConvertOptions(imgPath, temporary, AutomationFileSafety.ImageFormat(targetExt)), cancellationToken); return Task.CompletedTask; }, cancellationToken).ConfigureAwait(false);
            }

            progress.Report((double)(i + 1) / imageFiles.Count);
        }

        return;
    }

    private async Task ExecuteDocConvertStepAsync(
        WorkflowRunRecord record,
        WorkflowOptions options,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        if (_documentConverter == null || !_documentConverter.IsAvailable)
        {
            throw new InvalidOperationException(
                "文档转换不可用：" + (_documentConverter?.UnavailableReason ?? "未安装 LibreOffice 或 Microsoft Office。"));
        }

        var docExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".docx", ".doc", ".xlsx", ".xls", ".pptx", ".ppt", ".odt", ".rtf", ".txt"
        };

        var docFiles = WorkflowInputs(record, docExtensions, cancellationToken);

        if (docFiles.Count == 0)
        {
            progress.Report(1.0);
            return;
        }

        for (var i = 0; i < docFiles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var docPath = docFiles[i];
            var destPath = Path.Combine(record.TaskSubdirectory, "converted", "documents", Path.GetRelativePath(record.TaskSubdirectory, docPath) + ".pdf");
            if (!record.ConvertedFiles.ContainsKey(destPath))
            {
                AutomationFileSafety.ValidatePath(docPath);
                AutomationFileSafety.RequireNewOutput(destPath);
                record.ConvertedFiles[destPath] = await AutomationFileSafety.ConvertFileAsync(docPath, destPath,
                    temporary => _documentConverter.ConvertAsync(new ConvertOptions(docPath, temporary), cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            progress.Report((double)(i + 1) / docFiles.Count);
        }
    }

    // Use only the archive manifest, including on a retry. A file copied to the
    // output directory later is not an input for conversion or sorting.
    private static List<string> WorkflowInputs(WorkflowRunRecord record,
        IReadOnlySet<string> extensions, CancellationToken token)
    {
        var files = new List<string>();
        foreach (var entry in record.ExtractedEntries)
        {
            token.ThrowIfCancellationRequested();
            if (!extensions.Contains(Path.GetExtension(entry.FileName))) continue;
            var file = ArchivePathGuard.Prepare(record.TaskSubdirectory, entry.FileName, null);
            AutomationFileSafety.ValidatePath(file);
            AutomationFileSafety.VerifyResult(file, record.ExtractedDigests[entry.FileName], token);
            var info = new FileInfo(file);
            if (!info.Exists || (entry.Size > 0 && info.Length != entry.Size))
                throw new IOException("解压结果已改变，请重新运行工作流。");
            files.Add(file);
        }
        return files;
    }

    private Task ExecuteSmartOrganizeStepAsync(
        WorkflowRunRecord record,
        WorkflowOptions options,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        AutomationFileSafety.ValidatePath(record.TaskSubdirectory);
        cancellationToken.ThrowIfCancellationRequested();
        var entries = record.ExtractedEntries;
        if (entries.Count == 0)
        {
            progress.Report(1.0);
            return Task.CompletedTask;
        }

        var planner = new SmartOrganizePlanner();
        var plan = planner.Plan(entries, rootIsFresh: true, rootDirectory: record.TaskSubdirectory);

        if (plan.IsMovable)
        {
            foreach (var (name, digest) in record.ExtractedDigests)
                AutomationFileSafety.VerifyResult(ArchivePathGuard.Prepare(record.TaskSubdirectory, name, null),
                    digest, cancellationToken);
            var executor = new SmartOrganizeExecutor();
            var archiveNames = entries.Select(e => e.FileName).ToArray();
            var result = executor.Execute(plan, record.TaskSubdirectory, archiveNames, cancellationToken);
            if (!result.Executed || result.Blockers.Count != 0)
                throw new IOException("整理前检查未通过，请检查同名文件、目录权限及源文件是否有变动。");

            if (result.Failures.Count > 0)
            {
                if (result.MovedFiles.Count > 0)
                {
                    var rollback = result.UndoJournal?.Undo();
                    if (rollback is not { Executed: true, Failures.Count: 0, Blockers.Count: 0 }
                        || rollback.MovedFiles.Count != result.MovedFiles.Count)
                        throw new IOException("整理未完成，部分文件无法安全还原，请检查分类目录。" + result.Failures[0].Reason);
                }
                throw new InvalidOperationException($"智能整理部分文件失败：{result.Failures[0].Reason}");
            }
        }
        else throw new InvalidOperationException("分类整理计划无法安全执行，已保留解压结果。");
        progress.Report(1.0);
        return Task.CompletedTask;
    }
}
