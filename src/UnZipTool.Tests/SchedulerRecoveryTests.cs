using System.IO.Compression;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Models;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class SchedulerRecoveryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("FileBox-Recovery-").FullName;
    private readonly string _first;
    private readonly string _second;
    private readonly string _output;
    private readonly string _firstOutput;
    private readonly string _secondOutput;

    public SchedulerRecoveryTests()
    {
        _first = Path.Combine(_root, "first.png");
        _second = Path.Combine(_root, "second.png");
        _output = Path.Combine(_root, "converted");
        _firstOutput = Path.Combine(_output, "00000_first.png.jpg");
        _secondOutput = Path.Combine(_output, "00001_second.png.jpg");
        File.WriteAllText(_first, "first");
        File.WriteAllText(_second, "second");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Converter(Action<ImageConvertOptions, int> onConvert) : IImageConverter
    {
        public int Calls { get; private set; }
        public bool CanRead(string path) => true;
        public ImageConvertResult Convert(ImageConvertOptions options)
        {
            File.Copy(options.SourcePath, options.DestinationPath);
            onConvert(options, ++Calls);
            return new(options.DestinationPath, 1, 1, 1, 1);
        }
        public ImageConvertResult MergeToPdf(IReadOnlyList<string> sourcePaths, string destinationPath) =>
            throw new NotSupportedException();
    }

    private ScheduledTaskItem ImageTask(params string[] sources) =>
        new("conversion", "conversion", new(ScheduledTaskKind.ConvertImage, sources, _output));

    private static async Task Finished(ScheduledTaskItem task)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (task.IsExecuting || task.State is not (ScheduledTaskState.Canceled or ScheduledTaskState.Failed or ScheduledTaskState.Succeeded))
            await Task.Delay(10, timeout.Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstFileFailureOrCancellationLeavesACleanRetry(bool cancel)
    {
        var task = ImageTask(_first);
        var converter = new Converter((_, attempt) =>
        {
            if (attempt != 1) return;
            if (cancel) task.Cancel();
            else throw new IOException("synthetic failure");
        });
        using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), imageConverter: converter);
        scheduler.Enqueue(task);
        await Finished(task);
        Assert.Equal(cancel ? ScheduledTaskState.Canceled : ScheduledTaskState.Failed, task.State);
        Assert.False(Directory.Exists(_output));
        Assert.Equal("first", File.ReadAllText(_first));
        await scheduler.RetryAsync(task.Id);
        await Finished(task);
        Assert.Equal(ScheduledTaskState.Succeeded, task.State);
        Assert.Null(task.ErrorMessage);
        Assert.Equal("first", File.ReadAllText(_firstOutput));
        Assert.Single(Directory.EnumerateFiles(_output));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LostOrReplacedCompletedFileCannotBeSkippedOnRetry(bool delete)
    {
        var task = ImageTask(_first, _second);
        var converter = new Converter((_, attempt) =>
        {
            if (attempt == 2) throw new IOException("second failed");
        });
        using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), imageConverter: converter);
        scheduler.Enqueue(task);
        await Finished(task);
        Assert.Equal(ScheduledTaskState.Failed, task.State);
        Assert.Equal("first", File.ReadAllText(_firstOutput));
        Assert.False(File.Exists(_secondOutput));
        var timestamp = File.GetLastWriteTimeUtc(_firstOutput);
        if (delete) File.Delete(_firstOutput);
        else
        {
            File.WriteAllText(_firstOutput, "other");
            File.SetLastWriteTimeUtc(_firstOutput, timestamp);
        }
        var unrelated = Path.Combine(_output, "mine.txt");
        File.WriteAllText(unrelated, "keep");
        await scheduler.RetryAsync(task.Id);
        await Finished(task);
        Assert.Equal(ScheduledTaskState.Failed, task.State);
        Assert.Contains("丢失或内容已改变", task.ErrorMessage);
        Assert.False(File.Exists(_secondOutput));
        Assert.Equal(2, converter.Calls);
        if (delete) Assert.False(File.Exists(_firstOutput));
        else Assert.Equal("other", File.ReadAllText(_firstOutput));
        File.WriteAllText(_firstOutput, "first");
        await scheduler.RetryAsync(task.Id);
        await Finished(task);
        Assert.Equal(ScheduledTaskState.Succeeded, task.State);
        Assert.Equal("second", File.ReadAllText(_secondOutput));
        Assert.Equal("keep", File.ReadAllText(unrelated));
        Assert.Equal(3, converter.Calls);
    }

    [Fact]
    public async Task NewEmptyOutputCreatedByAnotherWriterIsNeverRemovedOrReused()
    {
        var task = ImageTask(_first);
        var converter = new Converter((_, _) => Directory.CreateDirectory(_output));
        using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), imageConverter: converter);
        scheduler.Enqueue(task);
        await Finished(task);
        Assert.Equal(ScheduledTaskState.Failed, task.State);
        Assert.True(Directory.Exists(_output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_output));
        Assert.Empty(Directory.EnumerateDirectories(_root, ".filebox-convert-*"));
        Assert.Equal("first", File.ReadAllText(_first));
    }

    private sealed class DocumentConverter : IDocumentConverter
    {
        public int Calls { get; private set; }
        public ConverterEngine ActiveEngine => ConverterEngine.LibreOffice;
        public IReadOnlyList<ConverterEngine> AvailableEngineKinds => [ActiveEngine];
        public bool IsAvailable => true;
        public string UnavailableReason => "";
        public string CapabilitySummary => "fixture";
        public IConverterEngine? TrySelectEngine(string sourcePath) => null;
        public Task<ConvertResult> ConvertAsync(ConvertOptions options, CancellationToken cancellationToken = default)
        {
            File.WriteAllText(options.DestinationPath, "fixture");
            if (++Calls == 1) throw new IOException("synthetic first failure");
            return Task.FromResult(new ConvertResult(options.DestinationPath, ActiveEngine, TimeSpan.Zero));
        }
    }

    [Fact]
    public async Task DocumentConversionCanRetryAfterTheFirstPartialFileFails()
    {
        var source = Path.Combine(_root, "input.txt");
        File.WriteAllText(source, "document");
        var task = new ScheduledTaskItem("doc", "doc", new(ScheduledTaskKind.ConvertDocument, [source], _output));
        var converter = new DocumentConverter();
        using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), documentConverter: converter);
        scheduler.Enqueue(task);
        await Finished(task);
        Assert.Equal(ScheduledTaskState.Failed, task.State);
        Assert.False(Directory.Exists(_output));
        Assert.Empty(Directory.EnumerateDirectories(_root, ".filebox-convert-*"));
        await scheduler.RetryAsync(task.Id);
        await Finished(task);
        Assert.Equal(ScheduledTaskState.Succeeded, task.State);
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(_output, "00000_input.txt.pdf")));
        Assert.Equal("document", File.ReadAllText(source));
        Assert.Equal(2, converter.Calls);
    }

    [Fact]
    public async Task CancellationAfterTheLastFileCommitIsReportedAsSuccess()
    {
        var task = ImageTask(_first);
        var converter = new Converter((_, _) => { });
        using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), imageConverter: converter);
        var canceledAfterCommit = false;
        int terminalEvents = 0;
        task.ProgressChanged += (item, value) =>
        {
            if (value == 1 && File.Exists(_firstOutput) && !canceledAfterCommit)
            {
                canceledAfterCommit = true;
                item.Cancel();
            }
        };
        task.StateChanged += item =>
        {
            if (item.State is ScheduledTaskState.Succeeded or ScheduledTaskState.Failed or ScheduledTaskState.Canceled)
                terminalEvents++;
        };
        scheduler.Enqueue(task);
        await Finished(task);
        Assert.True(canceledAfterCommit);
        Assert.Equal(ScheduledTaskState.Succeeded, task.State);
        Assert.Equal("已完成", task.StateText);
        Assert.Equal(1, terminalEvents);
        Assert.Equal("first", File.ReadAllText(_firstOutput));
    }

    [Fact]
    public async Task CancellationBetweenFilesStopsBeforeNextFileAndRetryResumesIt()
    {
        var task = ImageTask(_first, _second);
        var converter = new Converter((_, _) => { });
        using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), imageConverter: converter);
        task.ProgressChanged += (item, value) =>
        {
            if (value == 0.5 && item.RetryCount == 0) item.Cancel();
        };
        scheduler.Enqueue(task);
        await Finished(task);
        Assert.Equal(ScheduledTaskState.Canceled, task.State);
        Assert.True(File.Exists(_firstOutput));
        Assert.False(File.Exists(_secondOutput));
        await scheduler.RetryAsync(task.Id);
        await Finished(task);
        Assert.Equal(ScheduledTaskState.Succeeded, task.State);
        Assert.Equal(2, converter.Calls);
    }

    [Fact]
    public async Task ShutdownDeadlineOnlyLimitsWaitingAndFinalCleanupRemainsAwaitable()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        var converter = new Converter((_, _) =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        });
        using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), imageConverter: converter);
        var task = ImageTask(_first);
        scheduler.Enqueue(task);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<TimeoutException>(() => scheduler.ShutdownAsync(TimeSpan.FromMilliseconds(80)));
            Assert.True(task.IsExecuting);
            Assert.Equal(1, scheduler.RunningTaskCount);
            Assert.False(File.Exists(_firstOutput));
        }
        finally { release.Set(); }
        await scheduler.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ScheduledTaskState.Canceled, task.State);
        Assert.False(task.IsExecuting);
        Assert.False(Directory.Exists(_output));
        Assert.Equal(0, scheduler.RunningTaskCount);
    }

    [Fact]
    public async Task CancelingOneBoundaryWaitDoesNotCancelAnotherWaiterOrTheNextPause()
    {
        var pause = new TaskPauseController();
        pause.RequestPause();
        using var stop = new CancellationTokenSource();
        var canceled = pause.CheckBoundaryAsync(() => { }, stop.Token);
        var other = pause.CheckBoundaryAsync(() => { });
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        Assert.False(other.IsCompleted);
        pause.Resume();
        await other.WaitAsync(TimeSpan.FromSeconds(3));
        pause.RequestPause();
        var next = pause.CheckBoundaryAsync(() => { });
        Assert.False(next.IsCompleted);
        pause.Resume();
        await next.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task PausedWorkflowRestoresPartiallyOrganizedFilesAndCanRetry()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "input")).FullName;
        var file = Path.Combine(source, "archive.zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            using (var first = new StreamWriter(zip.CreateEntry("first.jpg").Open())) first.Write("first");
            using (var second = new StreamWriter(zip.CreateEntry("second.jpg").Open())) second.Write("second");
        }
        var options = new WorkflowOptions
        {
            SourceDirectory = source, OutputDirectory = _output, EnableSmartOrganize = true
        };
        var service = new ArchiveService();
        var record = WorkflowEngine.CreateRunRecord(file, options);
        var task = new ScheduledTaskItem(record.RunId, "workflow",
            new(ScheduledTaskKind.Workflow, [file], record.TaskSubdirectory), record, options);
        task.ProgressChanged += (item, _) =>
        {
            if (item.RetryCount == 0 && record.Steps[0].State == WorkflowStepState.Succeeded
                && record.Steps[1].State == WorkflowStepState.Pending) item.RequestPause();
        };
        using var scheduler = new CrossModeTaskScheduler(service, workflowEngine: new WorkflowEngine(service));
        scheduler.Enqueue(task);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (task.State is not (ScheduledTaskState.Paused or ScheduledTaskState.Failed))
            await Task.Delay(10, timeout.Token);
        Assert.Equal(ScheduledTaskState.Paused, task.State);
        Assert.Equal(ScheduledTaskState.Paused, record.OverallState);
        var firstFile = Path.Combine(record.TaskSubdirectory, "first.jpg");
        var secondFile = Path.Combine(record.TaskSubdirectory, "second.jpg");
        // Allow reads for validation and prevent moving the second file.
        using (File.Open(secondFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            task.Resume();
            await Finished(task);
            Assert.Equal(ScheduledTaskState.Failed, task.State);
            Assert.Contains("部分文件失败", task.ErrorMessage);
            Assert.Equal("first", File.ReadAllText(firstFile));
            Assert.Equal("second", File.ReadAllText(secondFile));
        }
        await scheduler.RetryAsync(task.Id);
        await Finished(task);
        Assert.True(task.State == ScheduledTaskState.Succeeded, task.ErrorMessage);
        Assert.Null(record.Steps[1].ErrorMessage);
        Assert.False(File.Exists(firstFile));
        Assert.False(File.Exists(secondFile));
        Assert.Equal(2, Directory.GetFiles(record.TaskSubdirectory, "*.jpg", SearchOption.AllDirectories).Length);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task SameLengthReplacementCannotBeConvertedOrOrganizedDuringWorkflowRetry()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "input")).FullName;
        var file = Path.Combine(source, "sample.zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        using (var stream = new StreamWriter(zip.CreateEntry("entry.png").Open())) stream.Write("right");
        var options = new WorkflowOptions
        {
            SourceDirectory = source, OutputDirectory = _output, EnableConvertImages = true, EnableSmartOrganize = true
        };
        var record = WorkflowEngine.CreateRunRecord(file, options);
        var converter = new Converter((_, count) =>
        {
            if (count == 1) throw new IOException("first failed");
        });
        var engine = new WorkflowEngine(new ArchiveService(), converter);
        await engine.ExecuteRunAsync(record, options, new(), default);
        Assert.Equal(WorkflowStepState.Succeeded, record.Steps[0].State);
        Assert.Equal(WorkflowStepState.Failed, record.Steps[1].State);
        var extracted = Path.Combine(record.TaskSubdirectory, "entry.png");
        var timestamp = File.GetLastWriteTimeUtc(extracted);
        File.WriteAllText(extracted, "other");
        File.SetLastWriteTimeUtc(extracted, timestamp);
        await engine.ExecuteRunAsync(record, options, new(), default);
        Assert.Equal(ScheduledTaskState.Failed, record.OverallState);
        Assert.Contains("丢失或内容已改变", record.ErrorMessage);
        Assert.Equal("other", File.ReadAllText(extracted));
        Assert.Equal(1, converter.Calls);
        Assert.True(File.Exists(file));
    }
}
