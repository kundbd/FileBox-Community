using System.IO.Compression;
using UnZipTool.App.Models;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class LocalBatchTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filebox-local-").FullName;

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    [InlineData(32, 3)]
    [InlineData(64, 64)]
    public async Task AllSelectedArchivesAreExtracted(int count, int bytes)
    {
        WpfTestApplication.Ensure();
        var sources = new List<string>();
        for (int i = 0; i < count; i++)
        {
            var path = Path.Combine(_root, $"项目 {i}.zip");
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            using var output = archive.CreateEntry("资料 📁/readme.bin").Open();
            output.Write(Enumerable.Repeat((byte)i, bytes).ToArray());
            sources.Add(path);
        }

        var vm = new MainViewModel();
        await vm.LoadFilesAsync(sources);
        Assert.Equal(count, vm.BatchItems.Count);
        await vm.ExtractHereCommand.ExecuteAsync(null);
        for (int i = 0; i < count; i++)
        {
            var item = vm.BatchItems[i];
            Assert.Equal(BatchItemState.Done, item.State);
            var result = Path.Combine(item.OutputDirectory, "资料 📁", "readme.bin");
            Assert.Equal(Enumerable.Repeat((byte)i, bytes).ToArray(), File.ReadAllBytes(result));
        }
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(2147483647L)]
    [InlineData(2147483648L)]
    [InlineData(2147483649L)]
    [InlineData(5368709120L)]
    [InlineData(5368709121L)]
    public async Task BatchCanScheduleLargeEntriesWithoutAllocatingTheirContent(long bytes)
    {
        WpfTestApplication.Ensure();
        var archive = new MetadataService(bytes);
        var vm = new MainViewModel(archive);
        var sources = Enumerable.Range(0, 3).Select(i => Path.Combine(_root, $"{i}.zip")).ToArray();
        foreach (var path in sources) File.WriteAllText(path, "metadata test");
        await vm.LoadFilesAsync(sources);
        Assert.All(vm.BatchItems, item => Assert.Equal(bytes, item.TotalSize));
        await vm.ExtractHereCommand.ExecuteAsync(null);
        Assert.Equal(sources, archive.Scheduled);
    }

    [Fact]
    public async Task EmptyBatchDoesNotScheduleAnExtraction()
    {
        WpfTestApplication.Ensure();
        var archive = new MetadataService(1);
        var vm = new MainViewModel(archive);
        await vm.LoadFilesAsync([]);
        Assert.Empty(vm.BatchItems);
        Assert.False(vm.ExtractHereCommand.CanExecute(null));
        Assert.Empty(archive.Scheduled);
    }

    [Fact]
    public async Task BatchPreservesFailureAlongsideValidArchives()
    {
        WpfTestApplication.Ensure();
        var good = Path.Combine(_root, "可读.zip");
        using (var archive = ZipFile.Open(good, ZipArchiveMode.Create))
            archive.CreateEntry("ok");
        var damaged = Path.Combine(_root, "损坏.zip");
        await File.WriteAllTextAsync(damaged, "invalid");
        var vm = new MainViewModel();
        await vm.LoadFilesAsync([damaged, good]);
        Assert.Equal(2, vm.BatchItems.Count);
        await vm.ExtractHereCommand.ExecuteAsync(null);
        Assert.Contains(vm.BatchItems, item => item.FilePath == damaged && item.State == BatchItemState.Failed);
        Assert.Contains(vm.BatchItems, item => item.FilePath == good && item.State == BatchItemState.Done);
    }

    private sealed class MetadataService(long size) : IArchiveService
    {
        public List<string> Scheduled { get; } = [];
        public bool IsSupportedFile(string path) => true;
        public IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path, string? password = null)
            => [new("example.bin", size, size, null)];
        public Task ExtractToDirectoryAsync(string path, string destination, IProgress<double>? progress = null,
            CancellationToken cancellationToken = default, string? password = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Scheduled.Add(path);
            return Task.CompletedTask;
        }

        public Task ExtractEntryAsync(string path, string key, string dest, CancellationToken token = default,
            string? password = null) => throw new NotSupportedException();
        public Task ExtractEntriesAsync(string path, string dest, IReadOnlyCollection<string> keys, IProgress<double>? progress = null,
            CancellationToken token = default, string? password = null) => throw new NotSupportedException();
    }

    public void Dispose() => Directory.Delete(_root, true);
}
