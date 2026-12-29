using System.IO.Compression;
using System.Text.Json;
using UnZipTool.App;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

[Collection("WPF window")]
public sealed class AutomationReliabilityTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("FileBox-Workflow-").FullName;
    private readonly string? _oldAuto = AutoExtractStore.DataDirectoryOverride;
    private readonly string? _oldWorkflow = WorkflowStore.DataDirectoryOverride;
    private readonly AutoExtractOptions _options;
    private readonly WorkflowOptions _workflow;
    private readonly DateTime _now = DateTime.UtcNow;

    public AutomationReliabilityTests()
    {
        var settings = Path.Combine(_root, "settings");
        AutoExtractStore.DataDirectoryOverride = WorkflowStore.DataDirectoryOverride = settings;
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        _options = new(source, Path.Combine(_root, "output"), SettleSeconds: 0);
        _workflow = new() { SourceDirectory = source, OutputDirectory = _options.OutputDirectory, SettleSeconds = 1 };
    }

    public void Dispose()
    {
        AutoExtractStore.DataDirectoryOverride = _oldAuto;
        WorkflowStore.DataDirectoryOverride = _oldWorkflow;
        Directory.Delete(_root, recursive: true);
    }

    private string MakeZip(string name = "sample.zip", string text = "original")
    {
        var path = Path.Combine(_options.SourceDirectory, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry("entry.txt").Open());
        writer.Write(text);
        return path;
    }

    private WorkflowFolderMonitor Monitor()
    {
        var monitor = new WorkflowFolderMonitor(new ArchiveService());
        monitor.UpdateOptions(_workflow);
        return monitor;
    }

    [Fact]
    public void LockedFileDoesNotStarveLaterFilesAndIncompleteVolumesAreNotDispatched()
    {
        var locked = MakeZip("a.zip");
        var stable = MakeZip("z.zip");
        var first = Path.Combine(_options.SourceDirectory, "volume.zip.001");
        var second = Path.Combine(_options.SourceDirectory, "volume.zip.002");
        File.WriteAllText(first, "part1");
        File.WriteAllText(second, "part2");
        using var monitor = Monitor();
        Assert.Empty(monitor.ScanPendingNow(_now));
        using (File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            File.AppendAllText(second, "more");
            Assert.Equal(stable, Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(2))));
            Assert.NotNull(monitor.LastError);
            Assert.Equal(first, Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(4))));
        }
        Assert.Equal(locked, Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(6))));
        Assert.Empty(monitor.ScanPendingNow(_now.AddSeconds(8)));
    }

    [Fact]
    public void CompletionIsBoundToTheDispatchEvenAfterReplacementAndFailure()
    {
        var file = MakeZip();
        using var monitor = Monitor();
        var claims = new List<WorkflowArchiveClaim>();
        monitor.ClaimReady += claims.Add;
        Assert.Empty(monitor.ScanPendingNow(_now));
        Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(2)));
        File.AppendAllText(file, "version2");
        Assert.Empty(monitor.ScanPendingNow(_now.AddSeconds(3)));
        Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(5)));
        Assert.Equal(2, claims.Count);
        monitor.Complete(claims[0], succeeded: true);
        Assert.False(monitor.IsAlreadyProcessed(file));
        monitor.Complete(claims[1], succeeded: false);
        Assert.False(monitor.IsAlreadyProcessed(file));
        Assert.Empty(monitor.ScanPendingNow(_now.AddSeconds(6)));
        Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(8)));
        monitor.Complete(claims[1], succeeded: true); // stale callback after a new dispatch
        Assert.False(monitor.IsAlreadyProcessed(file));
        monitor.Complete(claims[2], succeeded: true);
        Assert.True(monitor.IsAlreadyProcessed(file));
        using var reopened = Monitor();
        Assert.True(reopened.IsAlreadyProcessed(file));
    }

    [Fact]
    public async Task ReplacedFileCannotBeExtractedOnBehalfOfAnEarlierClaim()
    {
        var file = MakeZip();
        var snapshot = CandidateArchive.Inspect(file);
        Assert.NotNull(snapshot);
        var record = WorkflowEngine.CreateRunRecord(file, _workflow, snapshot);
        File.Move(file, file + ".old");
        MakeZip(text: "replacement with different length");
        await new WorkflowEngine(new ArchiveService()).ExecuteRunAsync(record, _workflow, new(), default);
        Assert.Equal(ScheduledTaskState.Failed, record.OverallState);
        Assert.False(Directory.Exists(record.TaskSubdirectory));
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(file + ".old"));
    }

    [Fact]
    public void BrokenWorkflowHistoryDoesNotSilentlyRestartProcessing()
    {
        MakeZip();
        Directory.CreateDirectory(WorkflowStore.DataDirectory);
        string path = Path.Combine(WorkflowStore.DataDirectory, "workflow-processed.json");
        File.WriteAllText(path, "[invalid]");
        using var monitor = Monitor();
        Assert.NotNull(monitor.LastError);
        Assert.Throws<IOException>(monitor.Start);
        Assert.Empty(monitor.ScanPendingNow(_now));
        Assert.Empty(monitor.ScanPendingNow(_now.AddSeconds(5)));
        Assert.Equal("[invalid]", File.ReadAllText(path));
    }

    [Fact]
    public void ScanFailureIsReportedSeparatelyAndGoodSiblingsStillComplete()
    {
        AutoExtractStore.SaveOptions(_options);
        MakeZip();
        var broken = Path.Combine(_options.SourceDirectory, "broken.zip.");
        File.WriteAllText(broken + "001", "part1");
        File.WriteAllText(broken + "003", "part3");
        var summary = AutoExtractRunner.Run();
        Assert.Equal(1, summary.FileScanErrors);
        Assert.Equal(0, summary.ArchiveFailures);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(1, summary.Succeeded);
        Assert.Single(AutoExtractStore.LoadProcessed());
        Assert.Equal(2, HeadlessCommands.RunAutoExtract());
    }

    [Fact]
    public void MissingDirectoryFailsInsteadOfReportingAnEmptySuccessfulScan()
    {
        AutoExtractStore.SaveOptions(_options);
        Directory.Move(_options.SourceDirectory, _options.SourceDirectory + ".moved");
        var summary = AutoExtractRunner.Run();
        Assert.Equal(1, summary.DirectoryErrors);
        Assert.True(summary.HasProblems);
        Assert.Equal(2, HeadlessCommands.RunAutoExtract());
        Assert.Empty(AutoExtractStore.LoadProcessed());
    }

    [Fact]
    public void SwitchingOutputKeepsIndependentProcessingHistoryAndHonorsReset()
    {
        AutoExtractStore.SaveOptions(_options);
        var archive = MakeZip();
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
        var output2 = Path.Combine(_root, "output-2");
        var second = AutoExtractStore.UpdateDirectories(_options.SourceDirectory, output2);
        Assert.Equal(_options.MaxExpandedBytes, second.MaxExpandedBytes);
        Assert.Equal(_options.SettleSeconds, second.SettleSeconds);
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
        Assert.Equal(2, AutoExtractStore.LoadProcessed().Count);
        AutoExtractStore.SaveOptions(_options);
        Assert.Equal(0, AutoExtractRunner.Run().Pending);
        AutoExtractStore.ClearProcessed();
        Assert.Empty(AutoExtractStore.LoadProcessed());
        Assert.Equal(1, AutoExtractRunner.Run().ArchiveFailures);
        foreach (var output in new[] { _options.OutputDirectory, output2 })
            Assert.Equal("original", File.ReadAllText(Path.Combine(output, "sample", "entry.txt")));
        Assert.True(File.Exists(archive));
    }

    [Fact]
    public void LegacyRecordsAreBoundToThePreviousDestinationWhenSavingANewDirectory()
    {
        AutoExtractStore.SaveOptions(_options);
        var archive = new FileInfo(MakeZip());
        AutoExtractStore.SaveProcessed([new(archive.FullName, archive.Length, archive.LastWriteTimeUtc, _now)]);
        Assert.Equal(0, AutoExtractRunner.Run().Pending);
        AutoExtractStore.UpdateDirectories(_options.SourceDirectory, Path.Combine(_root, "new"));
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
        Assert.Contains(AutoExtractStore.LoadProcessed(), item => item.OutputDirectory == _options.OutputDirectory);
    }

    [Fact]
    public void BusyStateBlocksOverlappingExecutionAndReset()
    {
        AutoExtractStore.SaveOptions(_options);
        MakeZip();
        using (AutoExtractStore.BeginRun())
        {
            Assert.Equal(1, AutoExtractRunner.Run().StateErrors);
            Assert.Throws<IOException>(AutoExtractStore.ClearProcessed);
            Assert.False(Directory.Exists(_options.OutputDirectory));
        }
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
    }

    [Fact]
    public async Task SimultaneousUpdatesKeepAllHistoryAndPublishParseableJson()
    {
        AutoExtractStore.SaveOptions(_options);
        var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            AutoExtractStore.SaveProcessed([new(Path.Combine(_root, i + ".zip"), i, _now, _now.AddSeconds(i))]);
            var options = _options with { MaxExpandedBytes = 100 + i };
            AutoExtractStore.SaveOptions(options);
            Assert.True(AutoExtractStore.LoadOptions().IsUsable);
        }));
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(8, AutoExtractStore.LoadProcessed().Count);
        Assert.InRange(AutoExtractStore.LoadOptions().MaxExpandedBytes, 100, 107);
        Assert.Empty(Directory.EnumerateFiles(AutoExtractStore.DataDirectory, "*.tmp"));
    }

    [Fact]
    public void FailedAtomicConfigReplacementDoesNotDestroyTheLastValidConfiguration()
    {
        AutoExtractStore.SaveOptions(_options);
        var previous = File.ReadAllBytes(AutoExtractStore.ConfigPath);
        using (File.Open(AutoExtractStore.ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Assert.Throws<IOException>(() => AutoExtractStore.SaveOptions(_options with { MaxExpandedBytes = 1 }));
            Assert.Contains(Path.GetFileName(AutoExtractStore.ConfigPath), error.Message);
            Assert.NotNull(error.InnerException);
        }
        Assert.Equal(previous, File.ReadAllBytes(AutoExtractStore.ConfigPath));
        Assert.Empty(Directory.EnumerateFiles(AutoExtractStore.DataDirectory, "*.tmp"));
    }

    [Fact]
    public void UnwritableLedgerIsReportedWithoutLosingTheCommittedFiles()
    {
        AutoExtractStore.SaveOptions(_options);
        var source = MakeZip();
        File.WriteAllText(AutoExtractStore.StatePath, "[]");
        using var hold = File.Open(AutoExtractStore.StatePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var result = AutoExtractRunner.Run();
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.StateErrors);
        Assert.Equal(0, result.ArchiveFailures);
        Assert.Equal("original", File.ReadAllText(Path.Combine(_options.OutputDirectory, "sample", "entry.txt")));
        Assert.True(File.Exists(source));
        Assert.Empty(AutoExtractStore.LoadProcessed());
        Assert.Empty(Directory.EnumerateFiles(AutoExtractStore.DataDirectory, "*.tmp"));
    }

    [Fact]
    public void InvalidConfigurationAndCorruptHistoryCannotDisableSafetyChecks()
    {
        var file = MakeZip();
        AutoExtractStore.SaveOptions(_options);
        Assert.ThrowsAny<ArgumentException>(() => AutoExtractStore.SaveOptions(_options with { MaxExpandedBytes = 0 }));
        Assert.ThrowsAny<ArgumentException>(() => AutoExtractStore.SaveOptions(_options with { SourceDirectory = "relative" }));
        Assert.ThrowsAny<ArgumentException>(() => AutoExtractStore.SaveOptions(_options with { SettleSeconds = -1 }));
        Assert.False((_workflow with { OutputDirectory = "relative" }).Validate().IsValid);
        File.WriteAllText(AutoExtractStore.ConfigPath, JsonSerializer.Serialize(_options with { MaxExpandedBytes = -1 }));
        Assert.True(AutoExtractRunner.Run().HasProblems);
        AutoExtractStore.SaveOptions(_options);
        File.WriteAllText(AutoExtractStore.StatePath, "[null]");
        Assert.Equal(1, AutoExtractRunner.Run().StateErrors);
        Assert.Equal("[null]", File.ReadAllText(AutoExtractStore.StatePath));
        Assert.False(Directory.Exists(_options.OutputDirectory));
        Assert.True(File.Exists(file));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void WorkflowPagePreservesCustomLimitAndTheWholeRetryRange(int retries)
    {
        var options = _workflow with { MaxRetries = retries, MaxExpandedBytes = 7349, SettleSeconds = 33 };
        WorkflowStore.SaveOptions(options);
        WpfTestApplication.Invoke(() =>
        {
            using var coordinator = new AutomationCoordinator(new ArchiveService());
            var view = new WorkflowView(coordinator);
            Assert.Equal(options, view.BuildOptions());
            Assert.False(coordinator.HasActiveWork);
        });
        Assert.Equal(options, WorkflowStore.LoadOptions());
    }

    [Fact]
    public async Task CoordinatorOnlyCompletesTheClaimAfterItsOwnWorkflowCommits()
    {
        var file = MakeZip();
        WorkflowStore.SaveOptions(_workflow);
        using var coordinator = new AutomationCoordinator(new ArchiveService());
        Assert.False(coordinator.HasActiveWork);
        Assert.Empty(coordinator.FolderMonitor.ScanPendingNow(_now));
        Assert.Single(coordinator.FolderMonitor.ScanPendingNow(_now.AddSeconds(2)));
        var task = Assert.Single(coordinator.Scheduler.Tasks);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (task.IsExecuting || task.State is ScheduledTaskState.Queued or ScheduledTaskState.Running)
            await Task.Delay(10, deadline.Token);
        Assert.Equal(ScheduledTaskState.Succeeded, task.State);
        Assert.False(coordinator.HasActiveWork);
        Assert.True(coordinator.FolderMonitor.IsAlreadyProcessed(file));
        Assert.Empty(coordinator.FolderMonitor.ScanPendingNow(_now.AddSeconds(4)));
        Assert.Single(coordinator.Scheduler.Tasks);
    }

    [Fact]
    public void StandaloneGzipUsesTheCustomBudgetAndPreservesTheSourceForRetry()
    {
        var file = Path.Combine(_options.SourceDirectory, "payload.txt.gz");
        using (var stream = new GZipStream(File.Create(file), CompressionMode.Compress))
            stream.Write(new byte[64]);
        var bytes = File.ReadAllBytes(file);
        AutoExtractStore.SaveOptions(_options with { MaxExpandedBytes = 8 });
        var skipped = AutoExtractRunner.Run();
        Assert.Equal(1, skipped.Skipped);
        Assert.Equal(0, skipped.Failed);
        Assert.Empty(AutoExtractStore.LoadProcessed());
        Assert.False(Directory.Exists(Path.Combine(_options.OutputDirectory, "payload.txt")));
        Assert.Equal(bytes, File.ReadAllBytes(file));
        AutoExtractStore.SaveOptions(_options with { MaxExpandedBytes = 64 });
        var result = AutoExtractRunner.Run();
        Assert.True(result.Succeeded == 1, result.LastError);
        Assert.Single(AutoExtractStore.LoadProcessed());
        Assert.Equal(new byte[64], File.ReadAllBytes(Path.Combine(_options.OutputDirectory, "payload.txt", "payload.txt")));
        Assert.Equal(bytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void LegacyMonitorRecordsAreScopedToTheFirstConfiguredDirectory()
    {
        var file = new FileInfo(MakeZip());
        Directory.CreateDirectory(WorkflowStore.DataDirectory);
        var key = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        File.WriteAllText(Path.Combine(WorkflowStore.DataDirectory, "workflow-processed.json"),
            JsonSerializer.Serialize(new[] { key }));
        using var monitor = Monitor();
        Assert.True(monitor.IsAlreadyProcessed(file.FullName));
        monitor.UpdateOptions(_workflow with { OutputDirectory = Path.Combine(_root, "other") });
        Assert.False(monitor.IsAlreadyProcessed(file.FullName));
        Assert.Empty(monitor.ScanPendingNow(_now));
        Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(2)));
    }

    [Fact]
    public void AlreadyCanceledAutomaticRunLeavesNoOutputsOrHistory()
    {
        AutoExtractStore.SaveOptions(_options);
        var source = MakeZip();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => AutoExtractRunner.Run(cancellation.Token));
        Assert.True(File.Exists(source));
        Assert.False(Directory.Exists(_options.OutputDirectory));
        Assert.Empty(AutoExtractStore.LoadProcessed());
        Assert.False(AutoExtractRunner.IsRunning);
    }
}
