using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace UnZipTool.App.Services;

/// <summary>Same Windows user/session owns one GUI; CLI operations run independently.</summary>
internal sealed class GuiInstanceCoordinator : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<CommandRequest> _requests = new();
    private readonly Task? _listener;
    internal bool IsOwner { get; }
    internal GuiInstanceCoordinator(string? scope = null)
    {
        scope ??= WindowsIdentity.GetCurrent().User!.Value + ":" + System.Diagnostics.Process.GetCurrentProcess().SessionId;
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..24];
        _pipeName = "FileBox.Community.Gui." + id;
        _mutex = new Mutex(false, "Local\\" + _pipeName);
        try { IsOwner = _mutex.WaitOne(0); }
        catch (AbandonedMutexException) { IsOwner = true; }
        if (IsOwner) _listener = Task.Run(ListenAsync);
    }

    internal bool TryPeek(out CommandRequest request) => _requests.TryPeek(out request);
    internal bool TryTake(out CommandRequest request) => _requests.TryDequeue(out request);
    internal async Task<bool> ForwardAsync(CommandRequest request)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(budget.Token).ConfigureAwait(false);
            var payload = JsonSerializer.SerializeToUtf8Bytes(request);
            if (payload.Length > 8192) return false;
            await pipe.WriteAsync(BitConverter.GetBytes(payload.Length), budget.Token).ConfigureAwait(false);
            await pipe.WriteAsync(payload, budget.Token).ConfigureAwait(false);
            var ack = new byte[1];
            await pipe.ReadExactlyAsync(ack, budget.Token).ConfigureAwait(false);
            return ack[0] == 1;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException) { return false; }
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                budget.CancelAfter(TimeSpan.FromSeconds(3));
                var length = new byte[4];
                await pipe.ReadExactlyAsync(length, budget.Token).ConfigureAwait(false);
                var size = BitConverter.ToInt32(length);
                if (size is < 1 or > 8192) continue;
                var payload = new byte[size];
                await pipe.ReadExactlyAsync(payload, budget.Token).ConfigureAwait(false);
                var request = JsonSerializer.Deserialize<CommandRequest>(payload);
                if (request.Action is not (CommandAction.LaunchGui or CommandAction.OpenWithGui or CommandAction.CompressWithGui)) continue;
                if (request.Action != CommandAction.LaunchGui && (string.IsNullOrWhiteSpace(request.Path) || !Path.IsPathFullyQualified(request.Path))) continue;
                if (_requests.Count >= 64) continue;
                _requests.Enqueue(request);
                await pipe.WriteAsync(new byte[] { 1 }, budget.Token).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                // A restricted desktop can deny pipe creation for the lifetime of the process.
                // Keep the first window functional without continuously retrying a denied operation.
                break;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or ArgumentException)
            {
                if (_stop.IsCancellationRequested) break;
                try { await Task.Delay(50, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener?.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
        if (IsOwner) _mutex.ReleaseMutex();
        _mutex.Dispose();
        // Cancellation source is not disposed while a listener may still be using it.
        if (_listener is null || _listener.IsCompleted) _stop.Dispose();
    }
}
