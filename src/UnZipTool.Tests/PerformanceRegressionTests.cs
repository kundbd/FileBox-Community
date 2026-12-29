using System.IO;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class PerformanceRegressionTests
{
    private static MainViewModel Model(IArchiveCreateService creator) => new(
        createService: creator);

    [Fact]
    public async Task 后台统计不阻塞getter且过期结果不能覆盖新摘要()
    {
        var creator = new SlowSummary(); var vm = Model(creator);
        try
        {
            vm.AddSourcePaths([@"C:\old"]);
            await creator.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("1 项来源", vm.SourceSummary);
            vm.AddSourcePaths([@"C:\new"]);
            Assert.True(creator.FirstToken.IsCancellationRequested);
            await WaitUntil(() => vm.SourceSummary.Contains("共 7 个文件"));
            creator.Release.TrySetResult();
            await creator.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(30);
            Assert.Contains("共 7 个文件", vm.SourceSummary);
            vm.ClearSourcesCommand.Execute(null);
            Assert.Equal("", vm.SourceSummary);
        }
        finally { creator.Release.TrySetResult(); vm.ClearSourcesCommand.Execute(null); }
    }

    [Fact]
    public async Task 压缩准备阶段已置忙且取消后不生成压缩包()
    {
        var creator = new SlowCreate(); var vm = Model(creator);
        vm.AddSourcePaths([@"C:\fixture.txt"]);
        await WaitUntil(() => vm.SourceSummary.Contains("共 1 个文件"));
        vm.DestinationPath=Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".zip");
        var run=vm.CreateArchiveCommand.ExecuteAsync(null);
        try
        {
            await creator.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(vm.IsBusy);
            Assert.False(vm.CreateArchiveCommand.CanExecute(null));
            vm.CancelCommand.Execute(null);
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(vm.IsBusy);
            Assert.Equal(0, creator.Created);
            Assert.Contains("取消", vm.StatusText);
            Assert.False(File.Exists(vm.DestinationPath));
        }
        finally { vm.CancelCommand.Execute(null); vm.ClearSourcesCommand.Execute(null); }
    }

    [Fact]
    public async Task 压缩完成后迟到进度不能覆盖100且不重复扫描()
    {
        var creator=new FastCreate(); var vm=Model(creator);
        vm.AddSourcePaths([@"C:\fixture.txt"]);
        await WaitUntil(() => vm.SourceSummary.Contains("共 1 个文件"));
        vm.DestinationPath=Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".zip");
        await vm.CreateArchiveCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, creator.Created); Assert.Equal(1, creator.Estimated);
        Assert.Equal(100d, vm.ProgressValue);
        await Task.Delay(130); creator.Progress!.Report(42);
        Assert.Equal(100d, vm.ProgressValue); Assert.Equal("100%", vm.ProgressText);
        vm.ClearSourcesCommand.Execute(null);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(!condition()) await Task.Delay(5,timeout.Token);
    }
    private sealed class SlowSummary : IArchiveCreateService
    {
        internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken FirstToken;
        public (int FileCount,long TotalBytes) EstimateWorkload(IReadOnlyList<string> paths,CancellationToken token=default)
        {
            if(paths.Count>1)return(7,700);
            FirstToken=token; Entered.TrySetResult();
            Release.Task.GetAwaiter().GetResult();
            Finished.TrySetResult(); return(999,999);
        }
        public Task<ArchiveCreateResult> CreateAsync(ArchiveCreateOptions options,IProgress<double>? progress=null,CancellationToken token=default)=>throw new NotSupportedException();
    }
    private sealed class SlowCreate : IArchiveCreateService
    {
        internal int Created;
        internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (int FileCount,long TotalBytes) EstimateWorkload(IReadOnlyList<string> paths,CancellationToken token=default) => (1,1);
        public async Task<ArchiveCreateResult> CreateAsync(ArchiveCreateOptions options,IProgress<double>? progress=null,CancellationToken token=default)
        {
            Entered.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(8), token);
            Created++;
            return new ArchiveCreateResult(options.DestinationPath,1,1,1);
        }
    }
    private sealed class FastCreate : IArchiveCreateService
    {
        internal int Estimated,Created; internal IProgress<double>? Progress;
        public (int FileCount,long TotalBytes) EstimateWorkload(IReadOnlyList<string> paths,CancellationToken token=default)
        {Interlocked.Increment(ref Estimated);return(1,100);}
        public Task<ArchiveCreateResult> CreateAsync(ArchiveCreateOptions options,IProgress<double>? progress=null,CancellationToken token=default)
        {Created++;Progress=progress;for(var i=0;i<20000;i++)progress?.Report(i%100);return Task.FromResult(new ArchiveCreateResult(options.DestinationPath,1,100,80));}
    }
}
