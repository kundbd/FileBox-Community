using SharpCompress.Archives;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class SevenZipPrototypeAcceptanceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-7z-accept-" + Guid.NewGuid().ToString("N"));
    public SevenZipPrototypeAcceptanceTests() => Directory.CreateDirectory(_root);
    private string At(string name) => Path.Combine(_root, name);
    private string Source()
    {
        var path = At("source.bin");
        File.WriteAllBytes(path, Enumerable.Range(0, 200000).Select(i => (byte)(i % 251)).ToArray());
        return path;
    }
    private void NoOutput() { Assert.False(File.Exists(At("result.7z"))); Assert.Empty(Directory.GetFiles(_root, "*.tmp.7z")); }
    private sealed class ImmediateProgress(Action<double> action) : IProgress<double> { public void Report(double value) => action(value); }

    [Theory]
    [InlineData("COM¹.txt")][InlineData("LPT³.bin")]
    [InlineData("bad?.txt")][InlineData("bad*.txt")][InlineData("bad|name")][InlineData("bad<name")]
    [InlineData("bad\"name")][InlineData("bad\u0001name")][InlineData("trailing.")][InlineData("trailing ")]
    public async Task WindowsInvalidNamesAreRejectedBeforeWriting(string name)
    {
        await Assert.ThrowsAnyAsync<ArgumentException>(() => new SevenZipPrototypeWriter().CreateAsync([new(Source(), name)], At("result.7z")));
        NoOutput();
    }

    [Fact]
    public async Task UnpairedSurrogateAndOversizedNameAreRejected()
    {
        var source = Source();
        foreach (var name in new[] { "bad" + '\ud800', new string('x', 4097) })
            await Assert.ThrowsAnyAsync<ArgumentException>(() => new SevenZipPrototypeWriter().CreateAsync([new(source, name)], At("result.7z")));
        NoOutput();
    }

    [Fact]
    public async Task CommitRaceDoesNotOverwriteConcurrentDestination()
    {
        var source = Source();
        var target = At("result.7z");
        var progress = new ImmediateProgress(value => { if (value >= 90 && !File.Exists(target)) File.WriteAllText(target, "concurrent-owner"); });
        await Assert.ThrowsAnyAsync<IOException>(() => new SevenZipPrototypeWriter().CreateAsync([new(source, "data.bin")], target, progress));
        Assert.Equal("concurrent-owner", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp.7z"));
    }

    [Fact]
    public async Task ChangedEmptySourceDoesNotDisappearSilently()
    {
        var source = At("empty.txt");
        File.WriteAllText(source, "");
        var progress = new ImmediateProgress(value => { if (value >= 90) File.WriteAllText(source, "added-during-creation"); });
        await Assert.ThrowsAnyAsync<IOException>(() => new SevenZipPrototypeWriter().CreateAsync([new(source, "empty.txt")], At("result.7z"), progress));
        NoOutput();
    }

    [Fact]
    public async Task CancellationAtValidationBoundaryDoesNotPublish()
    {
        using var cancel = new CancellationTokenSource();
        var progress = new ImmediateProgress(value => { if (value >= 90) cancel.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SevenZipPrototypeWriter().CreateAsync([new(Source(), "data.bin")], At("result.7z"), progress, cancel.Token));
        NoOutput();
    }

    [Fact]
    public async Task CompletionIsReportedAfterDestinationExists()
    {
        var values = new List<double>();
        var target = At("result.7z");
        var progress = new ImmediateProgress(value => { values.Add(value); if (value >= 100) Assert.True(File.Exists(target)); });
        await new SevenZipPrototypeWriter().CreateAsync([new(Source(), "🌍/data.bin")], target, progress);
        Assert.Equal(100, values[^1]);
        using var archive = ArchiveFactory.OpenArchive(target);
        Assert.Equal("🌍/data.bin", archive.Entries.Single().Key);
    }

    [Fact]
    public async Task OutputDirectoryJunctionIsRejected()
    {
        if (!OperatingSystem.IsWindows()) return;
        var real = At("real-output");
        var linked = At("linked-output");
        Directory.CreateDirectory(real);
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", linked, real }) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        if (!process.WaitForExit(10000)) { process.Kill(); throw new TimeoutException("Junction fixture creation timed out"); }
        Assert.Equal(0, process.ExitCode);
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => new SevenZipPrototypeWriter().CreateAsync([new(Source(), "data.bin")], Path.Combine(linked, "result.7z")));
            Assert.Empty(Directory.GetFiles(real));
        }
        finally { Directory.Delete(linked); }
    }

    public void Dispose()
    {
        var resolved = Path.GetFullPath(_root);
        if (!resolved.StartsWith(Path.Combine(Path.GetTempPath(), "filebox-7z-accept-"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected test directory");
        Directory.Delete(resolved, true);
    }
}
