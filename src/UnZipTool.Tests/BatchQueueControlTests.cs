using System.IO;
using System.Windows;
using UnZipTool.App.ViewModels;
using UnZipTool.App.Models;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class BatchQueueControlTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-queue-" + Guid.NewGuid().ToString("N"));
    public BatchQueueControlTests() { Directory.CreateDirectory(_root); WpfTestApplication.Ensure(); }
    private async Task<(MainViewModel Vm, GatedService Service)> Load(int count = 3)
    {
        var service = new GatedService(); var vm = new MainViewModel(service);
        var paths = Enumerable.Range(0,count).Select(i => Path.Combine(_root,$"archive-{i}.zip")).ToArray();
        foreach (var path in paths) File.WriteAllText(path, "fixture");
        await vm.LoadFilesAsync(paths); return (vm,service);
    }
    private static async Task Until(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (!condition()) { if (DateTime.UtcNow > end) throw new TimeoutException("Queue did not reach expected state."); await Task.Delay(5); }
    }
    [Fact] public async Task PauseFinishesCurrentThenResumeCompletesAndResets()
    {
        var (vm,service) = await Load(); var run = vm.ExtractHereCommand.ExecuteAsync(null);
        await Until(() => service.Paths.Count == 1); vm.PauseBatchQueue();
        Assert.True(vm.IsBatchPaused); Assert.Equal(BatchItemState.Extracting, vm.BatchItems[0].State);
        service.First.TrySetResult(); await Until(() => vm.BatchItems[0].State == BatchItemState.Done);
        Assert.Single(service.Paths); Assert.True(vm.IsBatchRunActive); Assert.True(vm.IsBatchEditable);
        vm.ResumeBatchQueue(); await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, service.Paths.Count); Assert.All(vm.BatchItems, i => Assert.Equal(BatchItemState.Done, i.State));
        Assert.False(vm.IsBatchPaused); Assert.False(vm.IsBatchRunActive); Assert.False(vm.IsBusy);
    }
    [Fact] public async Task CancelWhilePausedWakesQueueAndDoesNotStartNext()
    {
        var (vm,service) = await Load(); var run = vm.ExtractHereCommand.ExecuteAsync(null);
        await Until(() => service.Paths.Count == 1); vm.PauseBatchQueue(); service.First.TrySetResult();
        await Until(() => vm.BatchItems[0].State == BatchItemState.Done);
        vm.CancelCommand.Execute(null); await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(service.Paths); Assert.False(vm.IsBatchPaused); Assert.False(vm.IsBusy);
        Assert.All(vm.BatchItems.Skip(1), i => Assert.Equal(BatchItemState.Cancelled,i.State));
    }
    [Fact] public async Task PausedReorderChangesActualExecutionOrderAndCannotMoveCompletedItem()
    {
        var (vm,service) = await Load(4); var original = vm.BatchItems.ToArray();
        var run = vm.ExtractHereCommand.ExecuteAsync(null); await Until(() => service.Paths.Count == 1);
        Assert.False(vm.MoveBatchArchiveUp(original[3]));
        vm.PauseBatchQueue(); service.First.TrySetResult(); await Until(() => original[0].State == BatchItemState.Done);
        Assert.False(vm.MoveBatchArchiveDown(original[0])); Assert.False(vm.MoveBatchArchiveUp(original[1]));
        Assert.True(vm.MoveBatchArchiveUp(original[3]));
        vm.ResumeBatchQueue(); await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[]{original[0].FilePath,original[1].FilePath,original[3].FilePath,original[2].FilePath},service.Paths);
    }
    [Fact] public async Task IdleReorderAndPerItemDestinationAreUsed()
    {
        var (vm,service) = await Load(); var last = vm.BatchItems[2]; var output = Path.Combine(_root,"custom-output");
        Assert.True(vm.MoveBatchArchiveUp(last)); last.OutputDirectory = output;
        var run = vm.ExtractHereCommand.ExecuteAsync(null); service.First.TrySetResult(); await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(last.FilePath,service.Paths[1]); Assert.Equal(output,service.Destinations[1]); Assert.True(File.Exists(Path.Combine(output,"result.txt")));
    }
    [Fact] public async Task InactivePauseDoesNothing()
    {
        var (vm,_) = await Load(); vm.PauseBatchQueue(); Assert.False(vm.IsBatchPaused); Assert.False(vm.CanPauseBatchQueue);
    }
    private sealed class GatedService : IArchiveService
    {
        public TaskCompletionSource First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Paths { get; } = []; public List<string> Destinations { get; } = [];
        public bool IsSupportedFile(string path) => true;
        public IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path,string? password = null) => [new("result.txt",1,1,null)];
        public async Task ExtractToDirectoryAsync(string path,string dest,IProgress<double>? progress = null,CancellationToken cancellationToken = default,string? password = null)
        {
            Paths.Add(path); Destinations.Add(dest);
            if (Paths.Count == 1) await First.Task.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested(); Directory.CreateDirectory(dest); File.WriteAllText(Path.Combine(dest,"result.txt"),"x");
        }
        public Task ExtractEntryAsync(string path,string key,string dest,CancellationToken cancellationToken = default,string? password = null) => throw new NotSupportedException();
        public Task ExtractEntriesAsync(string path,string dest,IReadOnlyCollection<string> keys,IProgress<double>? progress = null,CancellationToken cancellationToken = default,string? password = null) => throw new NotSupportedException();
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root,true); }
}
