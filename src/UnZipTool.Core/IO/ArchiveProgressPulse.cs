using System.Runtime.ExceptionServices;

namespace UnZipTool.Core.IO;

/// <summary>Repeats the last measured progress during blocking codec work; never invents completed bytes.</summary>
internal sealed class ArchiveProgressPulse : IProgress<double>, IDisposable
{
    private readonly object _gate = new();
    private readonly IProgress<double>? _target;
    private readonly CancellationToken _cancellation;
    private readonly Thread? _pulse;
    private ExceptionDispatchInfo? _callbackError;
    private double _value;
    private bool _stopped;

    public ArchiveProgressPulse(IProgress<double>? target, CancellationToken cancellation)
    {
        _target = target;
        _cancellation = cancellation;
        if (target is not null)
        {
            // A slow observer must never queue more callbacks or block the codec thread pool.
            _pulse = new Thread(Pulse) { IsBackground = true, Name = "Archive progress" };
            _pulse.Start();
        }
    }

    public void Report(double value)
    {
        lock (_gate)
        {
            _callbackError?.Throw();
            if (_stopped || !double.IsFinite(value)) return;
            _value = Math.Max(_value, Math.Clamp(value, 0, 99.99));
            _target?.Report(_value);
        }
    }

    private void Pulse()
    {
        lock (_gate)
        {
            while (!_stopped && !_cancellation.IsCancellationRequested)
            {
                try { _target!.Report(_value); }
                catch (Exception error)
                {
                    _callbackError = ExceptionDispatchInfo.Capture(error);
                    return;
                }

                // Wait releases the gate so measured progress can be delivered immediately.
                if (!_stopped) Monitor.Wait(_gate, 12);
            }
        }
    }

    public void Complete()
    {
        Dispose();
        _callbackError?.Throw();
        _target?.Report(100);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            Monitor.PulseAll(_gate);
        }
        if (_pulse != null && Thread.CurrentThread != _pulse) _pulse.Join();
    }
}
