using System.Diagnostics;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

// The maximum gap is a wall-clock measurement. Run separately from the load tests.
[CollectionDefinition("Archive progress timing", DisableParallelization = true)]
public sealed class ProgressTimingCollection { }

[Collection("Archive progress timing")]
public sealed class EngineProgressRegressionTests
{
    [Theory]
    [InlineData(ArchiveWriteFormat.Zip)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    public async Task CancellationInsideOneLargeFile_PreservesTargetAndStopsCallbacks(ArchiveWriteFormat format)
    {
        var root = Path.Combine(Path.GetTempPath(), "filebox-progress-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "payload.bin");
            var bytes = new byte[8 * 1024 * 1024];
            new Random(20261011).NextBytes(bytes);
            File.WriteAllBytes(input, bytes);
            var destination = Path.Combine(root, "existing" + ArchiveWriteFormats.Extension(format));
            var sentinel = new byte[] { 12, 34, 56 };
            File.WriteAllBytes(destination, sentinel);
            using var cancellation = new CancellationTokenSource();
            var observer = new CancellingObserver(cancellation);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ArchiveCreateService().CreateAsync(
                new ArchiveCreateOptions([input], destination, Format: format), observer, cancellation.Token));
            var count = observer.Count;
            await Task.Delay(100);
            Assert.Equal(count, observer.Count);
            Assert.False(observer.Completed);
            Assert.Equal(sentinel, File.ReadAllBytes(destination));
            Assert.Equal(2, Directory.GetFiles(root).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task LongCompression_ReportsMonotonicProgressAtLeastTwentyHzAndStopsAfterReturn()
    {
        var root = Path.Combine(Path.GetTempPath(), "filebox-progress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "payload.bin");
            var payload = new byte[16 * 1024 * 1024];
            new Random(20261011).NextBytes(payload);
            File.WriteAllBytes(input, payload);
            var watch = Stopwatch.StartNew();
            var observer = new Observer(watch);
            await new ArchiveCreateService().CreateAsync(new ArchiveCreateOptions([input],
                Path.Combine(root, "payload.tar.bz2"), Format: ArchiveWriteFormat.TarBz2), observer);
            watch.Stop();
            var received = observer.Snapshot();
            await Task.Delay(100);
            Assert.Equal(received.Length, observer.Snapshot().Length);
            Assert.True(watch.Elapsed.TotalSeconds >= 1, "This workload must exercise a full second of progress.");
            Assert.Equal(100, received[^1].Value);
            var previousTime = 0.0;
            var previousValue = 0.0;
            var maxGap = 0.0;
            foreach (var sample in received)
            {
                Assert.InRange(sample.Value, previousValue, 100);
                maxGap = Math.Max(maxGap, sample.Milliseconds - previousTime);
                previousTime = sample.Milliseconds;
                previousValue = sample.Value;
            }
            maxGap = Math.Max(maxGap, watch.Elapsed.TotalMilliseconds - previousTime);
            Assert.True(received.Length >= watch.Elapsed.TotalSeconds * 20,
                $"Only {received.Length} callbacks in {watch.Elapsed.TotalSeconds:F3} seconds.");
            Assert.True(maxGap <= 50, $"Actual maximum callback gap {maxGap:F3} ms exceeds 50 ms.");
        }
        finally
        {
            var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!Path.GetFullPath(root).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unsafe cleanup path.");
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Observer(Stopwatch watch) : IProgress<double>
    {
        private readonly List<(double Value, double Milliseconds)> _samples = [];
        public void Report(double value) { lock (_samples) _samples.Add((value, watch.Elapsed.TotalMilliseconds)); }
        public (double Value, double Milliseconds)[] Snapshot() { lock (_samples) return _samples.ToArray(); }
    }

    private sealed class CancellingObserver(CancellationTokenSource cancellation) : IProgress<double>
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public bool Completed { get; private set; }
        public void Report(double value)
        {
            Interlocked.Increment(ref _count);
            if (value >= 100) Completed = true;
            if (value > 0) cancellation.Cancel();
        }
    }
}
