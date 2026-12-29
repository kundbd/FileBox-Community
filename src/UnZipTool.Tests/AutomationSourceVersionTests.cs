using System.IO.Compression;
using System.Text;
using System.Text.Json;
using UnZipTool.App;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

[Collection("WPF window")]
public sealed class AutomationSourceVersionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("FileBox-SourceVersion-").FullName;
    private readonly string? _oldAuto = AutoExtractStore.DataDirectoryOverride;
    private readonly string? _oldWorkflow = WorkflowStore.DataDirectoryOverride;
    private readonly AutoExtractOptions _options;
    private readonly WorkflowOptions _workflow;
    private readonly DateTime _now = DateTime.UtcNow;
    private readonly DateTime _stamp = new(2024, 1, 2, 3, 4, 6, DateTimeKind.Utc);

    public AutomationSourceVersionTests()
    {
        AutoExtractStore.DataDirectoryOverride = WorkflowStore.DataDirectoryOverride = Path.Combine(_root, "settings");
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        _options = new(source, Path.Combine(_root, "output"), SettleSeconds: 0);
        _workflow = new() { SourceDirectory = source, OutputDirectory = _options.OutputDirectory, SettleSeconds = 1 };
        AutoExtractStore.SaveOptions(_options);
    }

    public void Dispose()
    {
        AutoExtractStore.DataDirectoryOverride = _oldAuto;
        WorkflowStore.DataDirectoryOverride = _oldWorkflow;
        Directory.Delete(_root, recursive: true);
    }

    private string FilePath(string name) => Path.Combine(_options.SourceDirectory, name);

    private string WriteZip(string value, string name = "sample.zip")
    {
        var path = FilePath(name);
        using (var file = File.Create(path))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("entry.txt", CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(_stamp);
            using var output = entry.Open();
            output.Write(Encoding.UTF8.GetBytes(value));
        }
        File.SetLastWriteTimeUtc(path, _stamp);
        return path;
    }

    private WorkflowFolderMonitor OpenMonitor()
    {
        var monitor = new WorkflowFolderMonitor(new ArchiveService());
        monitor.UpdateOptions(_workflow);
        return monitor;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdenticalSizeAndTimeStillDetectNewBytesWithoutOverwritingPriorResults(bool replace)
    {
        var path = WriteZip("first");
        var previous = CandidateArchive.Inspect(path)!;
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
        Assert.Equal(0, AutoExtractRunner.Run().Pending);
        Assert.Equal(previous, CandidateArchive.Inspect(path));
        // Allow the native change-time clock to advance for an in-place edit.
        await Task.Delay(50);
        if (replace) File.Move(path, Path.Combine(_root, "original.zip"));
        WriteZip("other");
        var current = CandidateArchive.Inspect(path)!;
        Assert.Equal(previous.SizeBytes, current.SizeBytes);
        Assert.Equal(previous.ModifiedUtc, current.ModifiedUtc);
        Assert.NotNull(current.SourceVersion);
        Assert.NotEqual(previous.SourceVersion, current.SourceVersion);
        Assert.Throws<IOException>(() => previous.OpenStable());

        var conflict = AutoExtractRunner.Run();
        Assert.Equal(1, conflict.Pending);
        Assert.Equal(1, conflict.ArchiveFailures);
        var destination = Path.Combine(_options.OutputDirectory, "sample");
        Assert.Equal("first", File.ReadAllText(Path.Combine(destination, "entry.txt")));
        Directory.Move(destination, Path.Combine(_root, "prior-output"));
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
        Assert.Equal("other", File.ReadAllText(Path.Combine(destination, "entry.txt")));
        Assert.Equal(0, AutoExtractRunner.Run().Pending);
        Assert.Equal(2, AutoExtractStore.LoadProcessed().Select(item => item.SourceVersion).Distinct().Count());
    }

    [Fact]
    public void LegacyHistoryBindsOnceThenRecognizesASameMetadataReplacementAfterRestart()
    {
        var path = WriteZip("first");
        var source = CandidateArchive.Inspect(path)!;
        AutoExtractStore.SaveProcessed([new(path, source.SizeBytes, source.ModifiedUtc, _now)]);
        var legacyKey = $"{path}|{source.SizeBytes}|{source.ModifiedUtc.Ticks}";
        var ledger = Path.Combine(WorkflowStore.DataDirectory, "workflow-processed.json");
        File.WriteAllText(ledger, JsonSerializer.Serialize(new[] { legacyKey }));
        using (var monitor = OpenMonitor())
        {
            Assert.Empty(monitor.ScanPendingNow(_now));
            Assert.True(monitor.IsAlreadyProcessed(path));
        }
        Assert.Equal(0, AutoExtractRunner.Run().Pending);
        var bound = Assert.Single(AutoExtractStore.LoadProcessed());
        Assert.Equal(source.SourceVersion, bound.SourceVersion);
        Assert.Equal(_options.OutputDirectory, bound.OutputDirectory);
        Assert.Contains(source.SourceVersion!, File.ReadAllText(ledger));
        Assert.False(Directory.Exists(_options.OutputDirectory));

        File.Move(path, Path.Combine(_root, "previous.zip"));
        WriteZip("other");
        using var reopened = OpenMonitor();
        Assert.False(reopened.IsAlreadyProcessed(path));
        Assert.Empty(reopened.ScanPendingNow(_now));
        Assert.Equal(path, Assert.Single(reopened.ScanPendingNow(_now.AddSeconds(2))));
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
        Assert.Equal("other", File.ReadAllText(Path.Combine(_options.OutputDirectory, "sample", "entry.txt")));
    }

    [Fact]
    public void ReplacingOnlyTheLastVolumeInvalidatesLegacyAndNewHistoryAndRestartsSettling()
    {
        var first = FilePath("split.zip.001");
        var tail = FilePath("split.zip.002");
        File.WriteAllText(first, "piece");
        File.WriteAllText(tail, "first");
        File.SetLastWriteTimeUtc(first, _stamp);
        File.SetLastWriteTimeUtc(tail, _stamp);
        var original = CandidateArchive.Inspect(first)!;
        Assert.NotNull(original.VolumeFingerprint);
        AutoExtractStore.SaveProcessed([new(first, original.SizeBytes, original.ModifiedUtc, _now,
            _options.OutputDirectory, original.VolumeFingerprint)]);
        var upgraded = AutoExtractStore.LoadForScan([original], _options.OutputDirectory, default);
        Assert.Empty(AutoExtractPlanner.SelectPending([original], upgraded, _now, _options));

        using var monitor = OpenMonitor();
        Assert.Empty(monitor.ScanPendingNow(_now));
        Assert.Equal(first, Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(2))));
        monitor.MarkProcessed(first);
        Assert.True(monitor.IsAlreadyProcessed(first));

        void ReplaceTail(string value)
        {
            File.Move(tail, Path.Combine(_root, value + ".old"));
            File.WriteAllText(tail, value);
            File.SetLastWriteTimeUtc(tail, _stamp);
        }
        ReplaceTail("other");
        var updated = CandidateArchive.Inspect(first)!;
        Assert.Equal(original.VolumeFingerprint, updated.VolumeFingerprint);
        Assert.Equal(original.ModifiedUtc, updated.ModifiedUtc);
        Assert.Equal(original.SizeBytes, updated.SizeBytes);
        Assert.NotEqual(original.SourceVersion, updated.SourceVersion);
        Assert.Throws<IOException>(() => original.EnsureUnchanged());
        Assert.Single(AutoExtractPlanner.SelectPending([updated], upgraded, _now, _options));
        Assert.False(monitor.IsAlreadyProcessed(first));
        Assert.Empty(monitor.ScanPendingNow(_now.AddSeconds(3)));
        ReplaceTail("third");
        Assert.Empty(monitor.ScanPendingNow(_now.AddSeconds(5)));
        Assert.Equal(first, Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(7))));
    }

    [Fact]
    public void InaccessibleIdentityIsReportedAndDoesNotBlockReadableArchives()
    {
        var busy = WriteZip("first", "busy.zip");
        var ready = WriteZip("other", "ready.zip");
        using var monitor = OpenMonitor();
        using (File.Open(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = AutoExtractRunner.Run();
            Assert.Equal(1, result.Succeeded);
            Assert.Equal(1, result.FileScanErrors);
            Assert.Contains("busy.zip", result.LastError);
            Assert.Empty(monitor.ScanPendingNow(_now));
            Assert.Equal(ready, Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(2))));
            Assert.Contains("busy.zip", monitor.LastError);
        }
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
        Assert.Empty(monitor.ScanPendingNow(_now.AddSeconds(3)));
        Assert.Equal(busy, Assert.Single(monitor.ScanPendingNow(_now.AddSeconds(5))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1234")]
    [InlineData("XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX")]
    public void CorruptVersionRecordsCannotSilentlyRestartProcessing(string version)
    {
        var path = WriteZip("first");
        var source = CandidateArchive.Inspect(path)!;
        var record = new ProcessedArchive(path, source.SizeBytes, source.ModifiedUtc, _now,
            _options.OutputDirectory, SourceVersion: version);
        var json = JsonSerializer.Serialize(new[] { record });
        File.WriteAllText(AutoExtractStore.StatePath, json);
        Assert.Equal(1, AutoExtractRunner.Run().StateErrors);
        Assert.Equal(json, File.ReadAllText(AutoExtractStore.StatePath));
        Assert.False(Directory.Exists(_options.OutputDirectory));

        var key = $"{path}|{source.SizeBytes}|{source.ModifiedUtc.Ticks}||{_workflow.OutputDirectory}|{version}";
        var ledger = Path.Combine(WorkflowStore.DataDirectory, "workflow-processed.json");
        var keys = JsonSerializer.Serialize(new[] { key });
        File.WriteAllText(ledger, keys);
        using var monitor = OpenMonitor();
        Assert.NotNull(monitor.LastError);
        Assert.Empty(monitor.ScanPendingNow(_now));
        Assert.Empty(monitor.ScanPendingNow(_now.AddSeconds(4)));
        Assert.Equal(keys, File.ReadAllText(ledger));
    }

    [Fact]
    public void FailedLedgerUpgradeRetriesWithoutDispatchingTheOriginalFile()
    {
        var path = WriteZip("first");
        var source = CandidateArchive.Inspect(path)!;
        var key = $"{path}|{source.SizeBytes}|{source.ModifiedUtc.Ticks}||{_workflow.OutputDirectory}";
        var ledger = Path.Combine(WorkflowStore.DataDirectory, "workflow-processed.json");
        File.WriteAllText(ledger, JsonSerializer.Serialize(new[] { key }));
        using var monitor = OpenMonitor();
        using (File.Open(ledger, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Empty(monitor.ScanPendingNow(_now));
            Assert.NotNull(monitor.LastError);
            Assert.DoesNotContain(source.SourceVersion!, File.ReadAllText(ledger));
        }
        Assert.Empty(monitor.ScanPendingNow(_now.AddSeconds(2)));
        Assert.Null(monitor.LastError);
        Assert.Contains(source.SourceVersion!, File.ReadAllText(ledger));
        using var reopened = OpenMonitor();
        Assert.True(reopened.IsAlreadyProcessed(path));
    }
}
