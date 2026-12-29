using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UnZipTool.Core.IO;

/// <summary>Internal, explicitly scoped diagnostics. No paths, content or credentials are collected.</summary>
internal static class ArchiveWriteDiagnostics
{
    private static readonly AsyncLocal<Capture?> Ambient = new();
    public static Capture? Current => Ambient.Value;

    public static Capture BeginCapture()
    {
        var capture = new Capture(Ambient.Value);
        Ambient.Value = capture;
        return capture;
    }

    internal enum Stage
    {
        PathValidation, DirectoryCreate, InputOpen, FileCreate, ReadDecode,
        CheckContent, WriteBuffer, ProgressCallback, DecoderClose, FlushBuffer,
        Metadata, OutputClose, Publish, Cleanup, AncestorWalk, AttributeQuery, AttributeFallback
    }

    private static readonly string[] Labels =
    [
        "path_validation", "directory_create", "input_open", "file_create",
        "read_decode", "check_content", "write_buffer", "progress_callback", "decoder_close",
        "flush_buffer", "metadata", "output_close", "publish", "cleanup",
        "ancestor_walk", "attribute_query", "attribute_fallback"
    ];

    public sealed class Capture : IDisposable
    {
        private readonly Capture? _previous;
        private readonly long[] _ticks = new long[Labels.Length];
        private readonly long[] _calls = new long[Labels.Length];
        private readonly long[] _kernel = new long[Labels.Length];
        private readonly long[] _user = new long[Labels.Length];
        private readonly long[] _cpuCalls = new long[Labels.Length];
        private readonly long[] _cpuUnavailable = new long[Labels.Length];
        private bool _disposed;
        internal Capture(Capture? previous) => _previous = previous;
        internal Measurement Measure(Stage stage) => new(this, stage);
        internal void Record(Stage stage, long elapsed, bool cpuRequested, ThreadCpu? before, ThreadCpu? after)
        {
            int index = (int)stage;
            Interlocked.Add(ref _ticks[index], elapsed);
            Interlocked.Increment(ref _calls[index]);
            if (!cpuRequested) return;
            if (before is { } start && after is { } end &&
                start.ManagedThread == end.ManagedThread && end.Kernel >= start.Kernel && end.User >= start.User)
            {
                Interlocked.Add(ref _kernel[index], end.Kernel - start.Kernel);
                Interlocked.Add(ref _user[index], end.User - start.User);
                Interlocked.Increment(ref _cpuCalls[index]);
            }
            else Interlocked.Increment(ref _cpuUnavailable[index]);
        }

        public object Snapshot() => new
        {
            stages = Labels.Select((label, index) => new
            {
                stage = label, calls = Interlocked.Read(ref _calls[index]),
                milliseconds = Interlocked.Read(ref _ticks[index]) * 1000d / Stopwatch.Frequency,
                thread_cpu_calls = Interlocked.Read(ref _cpuCalls[index]),
                thread_cpu_unavailable_calls = Interlocked.Read(ref _cpuUnavailable[index]),
                thread_kernel_milliseconds = Interlocked.Read(ref _cpuCalls[index]) > 0
                    ? Interlocked.Read(ref _kernel[index]) / 10000d : (double?)null,
                thread_user_milliseconds = Interlocked.Read(ref _cpuCalls[index]) > 0
                    ? Interlocked.Read(ref _user[index]) / 10000d : (double?)null
            }).ToArray(),
            note = "Wall-clock totals are inclusive; ancestor_walk/attribute_query nest within path_validation. Parallel calls may overlap. Thread CPU measured only for attribute_query/output_close; coarse OS accounting and instrumentation overhead prevent exact wall-minus-CPU wait attribution. Null means no valid CPU samples. Snapshot after completion. Flush is managed-buffer flush, not durable disk flush."
        };

        public void Dispose()
        {
            if (_disposed) return;
            Ambient.Value = _previous;
            _disposed = true;
        }
    }

    internal readonly struct Measurement : IDisposable
    {
        private readonly Capture _capture;
        private readonly Stage _stage;
        private readonly long _started;
        private readonly bool _cpuRequested;
        private readonly ThreadCpu? _threadCpu;
        internal Measurement(Capture capture, Stage stage)
        {
            _capture = capture;
            _stage = stage;
            _cpuRequested = stage is Stage.AttributeQuery or Stage.OutputClose;
            _threadCpu = _cpuRequested ? ReadThreadCpu() : null;
            _started = Stopwatch.GetTimestamp();
        }
        public void Dispose()
        {
            long elapsed = Stopwatch.GetTimestamp() - _started;
            var after = _cpuRequested ? ReadThreadCpu() : null;
            _capture.Record(_stage, elapsed, _cpuRequested, _threadCpu, after);
        }
    }

    internal readonly record struct ThreadCpu(long Kernel, long User, int ManagedThread);

    private static ThreadCpu? ReadThreadCpu()
    {
        if (!OperatingSystem.IsWindows()) return null;
        // Current-thread pseudo handle is not owned; never close it.
        if (!GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user)) return null;
        return new(kernel, user, Environment.CurrentManagedThreadId);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited,
        out long kernel, out long user);
}