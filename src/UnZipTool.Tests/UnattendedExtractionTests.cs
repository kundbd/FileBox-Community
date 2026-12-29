using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using UnZipTool.App;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Models;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

[Collection("WPF window")]
public sealed class UnattendedExtractionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("FileBox-Test-").FullName;
    private readonly string? _originalData = AutoExtractStore.DataDirectoryOverride;
    private readonly string _archive;
    [Theory]
    [InlineData("--auto-extract")]
    [InlineData("--register-shell")]
    [InlineData("--unregister-shell")]
    public void PathValueCannotChangeRegistryOrStartATask(string argument)
    {
        var parsed = HeadlessCommands.Parse(["--extract", argument, "--quiet"]);
        Assert.Equal(CommandAction.Extract, parsed.Action);
        Assert.Equal(argument, parsed.Path);
        Assert.Equal(CommandAction.LaunchGui, HeadlessCommands.Parse([argument, "--register-shell"]).Action);
    }

    private readonly string _output;
    private readonly AutoExtractOptions _options;

    public UnattendedExtractionTests()
    {
        AutoExtractStore.DataDirectoryOverride = Path.Combine(_root, "settings");
        var input = Directory.CreateDirectory(Path.Combine(_root, "input")).FullName;
        _options = new AutoExtractOptions(input, Path.Combine(_root, "out"), SettleSeconds: 0);
        _archive = Path.Combine(input, "资料 01.zip");
        _output = Path.Combine(_options.OutputDirectory, "资料 01");
        using var zip = ZipFile.Open(_archive, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("课表.txt").Open());
        writer.Write("第一课");
    }

    public void Dispose()
    {
        AutoExtractStore.DataDirectoryOverride = _originalData;
        Directory.Delete(_root, true);
    }

    [Fact]
    public void ExistingResultIsNotOverwrittenAndNextRunCanRecover()
    {
        AutoExtractStore.SaveOptions(_options);
        // Old or hand-edited preferences must never opt an unattended task into deleting input.
        var config = File.ReadAllText(AutoExtractStore.ConfigPath);
        File.WriteAllText(AutoExtractStore.ConfigPath,
            config.Insert(config.IndexOf('{') + 1, "\"DeleteSourceAfterSuccess\":true,"));
        Directory.CreateDirectory(_output);
        var path = Path.Combine(_output, "课表.txt");
        File.WriteAllText(path, "保留");
        Assert.Equal(1, AutoExtractRunner.Run().Failed);
        Assert.Empty(AutoExtractStore.LoadProcessed());
        Assert.Equal("保留", File.ReadAllText(path));
        Assert.True(File.Exists(_archive));

        Directory.Move(_output, _output + ".saved");
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
        Assert.Equal("第一课", File.ReadAllText(path));
        Assert.True(File.Exists(_archive));
        Assert.Single(AutoExtractStore.LoadProcessed());
        Assert.Empty(Directory.EnumerateDirectories(_options.OutputDirectory, ".filebox-extract-*"));
    }

    [Fact]
    public void LimitChosenByUserAndDefaultSourceRetentionAreRespected()
    {
        AutoExtractStore.SaveOptions(_options with { MaxExpandedBytes = 1 });
        Assert.Equal(1, AutoExtractRunner.Run().Skipped);
        Assert.False(Directory.Exists(_output));
        Assert.Empty(AutoExtractStore.LoadProcessed());

        AutoExtractStore.SaveOptions(_options);
        Assert.Equal(1, AutoExtractRunner.Run().Succeeded);
        Assert.True(File.Exists(_archive));
        Assert.Equal(0, AutoExtractRunner.Run().Pending);
    }

    [Fact]
    public void ContextMenuDoesNotMergeResultsOrReplaceUserFiles()
    {
        var output = Path.Combine(_options.SourceDirectory, "资料 01_解压后");
        Assert.Equal(0, HeadlessCommands.RunExtract(_archive, quiet: true));
        var path = Path.Combine(output, "课表.txt");
        File.WriteAllText(path, "保留");
        Assert.Equal(HeadlessCommands.ExtractExitCode.ServiceFailure,
            HeadlessCommands.RunExtract(_archive, quiet: true));
        Assert.Equal("保留", File.ReadAllText(path));
        Assert.True(File.Exists(_archive));
    }

    [Fact]
    public async Task CancellationAtPauseBoundaryLeavesWorkflowRetryable()
    {
        var workflow = new WorkflowOptions
        {
            SourceDirectory = _options.SourceDirectory,
            OutputDirectory = _options.OutputDirectory,
            EnableExtract = true
        };
        var record = WorkflowEngine.CreateRunRecord(_archive, workflow);
        using var stop = new CancellationTokenSource();
        var pause = new TaskPauseController();
        pause.RequestPause();
        var engine = new WorkflowEngine(new ArchiveService());
        var execution = engine.ExecuteRunAsync(record, workflow, pause, stop.Token);
        Assert.Equal(ScheduledTaskState.Paused, record.OverallState);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(ScheduledTaskState.Canceled, record.OverallState);
        Assert.NotNull(record.FinishedAt);
        Assert.Null(record.Steps[0].StartedAt);

        await engine.ExecuteRunAsync(record, workflow, new TaskPauseController(), CancellationToken.None);
        Assert.Equal(ScheduledTaskState.Succeeded, record.OverallState);
        Assert.Equal("第一课", File.ReadAllText(Path.Combine(record.TaskSubdirectory, "课表.txt")));
    }

    [Fact]
    public void BadArchiveDoesNotStopTheBatchOrMarkFailuresAsDone()
    {
        var damaged = Path.Combine(_options.SourceDirectory, "older.zip");
        File.WriteAllText(damaged, "not a zip");
        File.SetLastWriteTimeUtc(damaged, DateTime.UtcNow.AddMinutes(-10));
        AutoExtractStore.SaveOptions(_options);
        var result = AutoExtractRunner.Run();
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(1, result.Failed);
        Assert.Equal("第一课", File.ReadAllText(Path.Combine(_output, "课表.txt")));
        Assert.Equal(_archive, Assert.Single(AutoExtractStore.LoadProcessed()).Path);
        Assert.Equal(1, AutoExtractRunner.Run().Failed);
        Assert.True(File.Exists(damaged));
    }

    [Fact]
    public async Task RetryDoesNotRecreateMissingSuccessfulWorkflowOutput()
    {
        var options = new WorkflowOptions { SourceDirectory = _options.SourceDirectory, OutputDirectory = _options.OutputDirectory };
        var record = WorkflowEngine.CreateRunRecord(_archive, options);
        var engine = new WorkflowEngine(new ArchiveService());
        await engine.ExecuteRunAsync(record, options, new TaskPauseController(), CancellationToken.None);
        Assert.Equal(ScheduledTaskState.Succeeded, record.OverallState);
        Directory.Move(record.TaskSubdirectory, record.TaskSubdirectory + "-saved");
        await engine.ExecuteRunAsync(record, options, new TaskPauseController(), CancellationToken.None);
        Assert.Equal(ScheduledTaskState.Failed, record.OverallState);
        Assert.False(Directory.Exists(record.TaskSubdirectory));
    }

    [Fact]
    public async Task WorkflowLeavesNestedArchiveAndUnrelatedFilesAlone()
    {
        using (var zip = ZipFile.Open(_archive, ZipArchiveMode.Update))
        using (var file = new StreamWriter(zip.CreateEntry("project/data.csv").Open()))
            file.Write("1,2");
        var options = new WorkflowOptions
        {
            SourceDirectory = _options.SourceDirectory, OutputDirectory = _options.OutputDirectory,
            EnableSmartOrganize = true
        };
        var record = WorkflowEngine.CreateRunRecord(_archive, options);
        var engine = new WorkflowEngine(new ArchiveService());
        await engine.ExecuteRunAsync(record, options, new TaskPauseController(), CancellationToken.None);
        Assert.Equal(ScheduledTaskState.Failed, record.OverallState);
        Assert.Equal(WorkflowStepState.Succeeded, record.Steps[0].State);
        Assert.Equal(WorkflowStepState.Failed, record.Steps[1].State);
        var extra = Path.Combine(record.TaskSubdirectory, "new.txt");
        File.WriteAllText(extra, "user");
        await engine.ExecuteRunAsync(record, options, new TaskPauseController(), CancellationToken.None);
        Assert.Equal("user", File.ReadAllText(extra));
        Assert.Equal("第一课", File.ReadAllText(Path.Combine(record.TaskSubdirectory, "课表.txt")));
        Assert.Equal("1,2", File.ReadAllText(Path.Combine(record.TaskSubdirectory, "project", "data.csv")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SchedulerCreatesReadableZipsFromTheSameInputsAsTheDesktop(bool separate)
    {
        string[] files = Enumerable.Range(0, 12).Select(i => Path.Combine(_root, $"文件 {i}.txt")).ToArray();
        foreach (var path in files) File.WriteAllText(path, Path.GetFileName(path));
        File.WriteAllText(files[0] + ".zip", "keep");
        var tasks = TaskSchedulerView.CreateCompressionTasks(files, separate).ToList();
        Assert.Equal(separate ? files.Length : 1, tasks.Count);
        using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), new ArchiveCreateService());
        foreach (var task in tasks) scheduler.Enqueue(task);
        foreach (var task in tasks)
        {
            await WaitForTask(task);
            Assert.True(task.State == ScheduledTaskState.Succeeded, task.ErrorMessage);
            using var archive = ZipFile.OpenRead(task.Input.DestinationPath);
            Assert.Equal(separate ? 1 : files.Length, archive.Entries.Count);
            foreach (var entry in archive.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                Assert.Equal(entry.Name, reader.ReadToEnd());
            }
        }
        Assert.Equal("keep", File.ReadAllText(files[0] + ".zip"));
        Assert.Empty(Directory.EnumerateFiles(_root, ".filebox-*"));
    }

    [Theory]
    [InlineData(ScheduledTaskKind.Compress)]
    [InlineData(ScheduledTaskKind.Extract)]
    public async Task RetryingAfterAFailurePreservesFilesAddedLater(ScheduledTaskKind kind)
    {
        var input = Path.Combine(_root, "missing.zip");
        var task = new ScheduledTaskItem("retry", "retry", new(kind, [input], _output));
        using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), new ArchiveCreateService());
        scheduler.Enqueue(task);
        await WaitForTask(task);
        Assert.Equal(ScheduledTaskState.Failed, task.State);

        File.Copy(_archive, input);
        var protectedPath = kind == ScheduledTaskKind.Extract ? Path.Combine(_output, "课表.txt") : _output;
        Directory.CreateDirectory(Path.GetDirectoryName(protectedPath)!);
        await File.WriteAllTextAsync(protectedPath, "keep");
        await scheduler.RetryAsync(task.Id);
        await WaitForTask(task);
        Assert.Equal(ScheduledTaskState.Failed, task.State);
        Assert.Equal("keep", await File.ReadAllTextAsync(protectedPath));
    }

    private static async Task WaitForTask(ScheduledTaskItem item)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (item.IsExecuting || item.State is not (ScheduledTaskState.Succeeded or ScheduledTaskState.Failed or ScheduledTaskState.Canceled))
            await Task.Delay(20, timeout.Token);
    }

    [Fact]
    public async Task BuiltInSfxTemplateCreatesAnExecutableThatExtractsItsOwnPayload()
    {
        string input = Path.Combine(_root, "文档 α.txt");
        await File.WriteAllTextAsync(input, "Local round trip");
        var executable = Path.Combine(_root, "文件包.exe");
        using var template = typeof(MainViewModel).Assembly.GetManifestResourceStream("FileBox.SfxTemplate");
        Assert.NotNull(template);
        string password = Guid.NewGuid().ToString("N");
        await SelfExtractingArchive.CreateAsync(
            new ArchiveCreateOptions([input], executable, ArchiveWriteFormat.Zip, Password: password), template);
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _root,
            ArgumentList = { "--extract", _output, "--password-env", "FILEBOX_TEST_INPUT" }
        };
        info.Environment["FILEBOX_TEST_INPUT"] = password;
        info.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(_root, "runtime");
        using var process = Process.Start(info)!;
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2)); }
        finally { if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(); } }
        Assert.Equal(0, process.ExitCode);
        Assert.Equal(await File.ReadAllBytesAsync(input),
            await File.ReadAllBytesAsync(Path.Combine(_output, Path.GetFileName(input))));
    }
}
