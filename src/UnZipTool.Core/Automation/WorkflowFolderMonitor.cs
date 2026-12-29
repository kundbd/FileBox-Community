using System.IO;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.Core.Automation;

/// <summary>One dispatch. The path alone cannot identify a file version or the task that owns it.</summary>
public sealed class WorkflowArchiveClaim
{
    internal WorkflowArchiveClaim(CandidateArchive source, WorkflowOptions options, string key) =>
        (Source, Options, Key) = (source, options, key);

    public CandidateArchive Source { get; }
    public string Path => Source.Path;
    public WorkflowOptions Options { get; }
    internal string Key { get; }
}

/// <summary>Two stable observations, one claim per version and no dispatch after Stop.</summary>
public sealed class WorkflowFolderMonitor : IDisposable
{
    private readonly IArchiveService _archiveService;
    private readonly object _sync = new();
    private readonly object _scanSync = new();
    private readonly Dictionary<string, (string Fingerprint, DateTime Since)> _observed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WorkflowArchiveClaim> _claimed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WorkflowArchiveClaim> _failed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _processed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string? OldKey, string Key)> _ledgerChanges = [];
    private readonly string _stateFile;
    private CancellationTokenSource? _cts;
    private Task _loop = Task.CompletedTask;
    private WorkflowOptions _options = new();
    private bool _disposed;
    private bool _ledgerAvailable;
    private volatile string? _lastError;
    private volatile string? _scanError;
    public event Action<WorkflowArchiveClaim>? ClaimReady;
    public event Action<string>? ArchiveReady;
    public event Action<string>? LogMessage;
    public string? LastError => _lastError ?? _scanError;
    public bool IsStarted { get { lock (_sync) return _cts is { IsCancellationRequested: false }; } }
    public WorkflowOptions Options { get { lock (_sync) return _options; } }

    public WorkflowFolderMonitor(IArchiveService archiveService, string? stateFile = null)
    {
        _archiveService = archiveService;
        _stateFile = stateFile ?? Path.Combine(WorkflowStore.DataDirectory, "workflow-processed.json");
        LoadLedger();
    }

    private void Error(string message)
    {
        _lastError = message;
        LogMessage?.Invoke(message);
    }

    private void ScanError(string message)
    {
        _scanError = message;
        LogMessage?.Invoke(message);
    }

    private void LoadLedger()
    {
        try
        {
            _processed.UnionWith(ReadLedger());
            if (!string.IsNullOrWhiteSpace(_options.OutputDirectory)) ScopeLegacyKeys();
            _ledgerAvailable = true;
            _lastError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            _ledgerAvailable = false;
            Error("无法读取工作流处理记录，已暂停派发。" + ex.Message);
        }
    }

    private string[] ReadLedger()
    {
        var keys = AutomationStateFile.Read<string[]>(_stateFile) ?? [];
        if (keys.Any(key => !ValidKey(key))) throw new InvalidDataException("工作流处理记录中存在无效条目。");
        return keys;

        static bool ValidKey(string? key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            var fields = key.Split('|');
            if (fields.Length is not (3 or 5 or 6) || string.IsNullOrWhiteSpace(fields[0])
                || !long.TryParse(fields[1], out var length) || length < 0
                || !long.TryParse(fields[2], out var ticks) || ticks < 0 || ticks > DateTime.MaxValue.Ticks)
                return false;
            if (fields.Length == 3) return true;
            return (fields[3].Length == 0 || CandidateArchive.IsVersionDigest(fields[3]))
                && !string.IsNullOrWhiteSpace(fields[4])
                && (fields.Length == 5 || CandidateArchive.IsVersionDigest(fields[5]));
        }
    }

    private void ScopeLegacyKeys()
    {
        // Old ledgers used only path, length and time. Associate those entries
        // with the original output directory on the first configuration load.
        foreach (var legacy in _processed.Where(key => key.Count(c => c == '|') == 2).ToArray())
            UpgradeKey(legacy, legacy + "||" + OutputLockRegistry.NormalizePath(_options.OutputDirectory));
    }

    public void UpdateOptions(WorkflowOptions options)
    {
        var (valid, error) = options.Validate();
        if (!valid) throw new ArgumentException(error);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var restart = IsStarted;
            Stop();
            _options = options;
            _observed.Clear();
            _scanError = null;
            ScopeLegacyKeys();
            if (restart) Start();
        }
    }

    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsStarted) return;
            var (valid, error) = _options.Validate();
            if (!valid) throw new ArgumentException(error);
            if (!Directory.Exists(_options.SourceDirectory)) throw new DirectoryNotFoundException("监控目录不存在。");
            if (!_ledgerAvailable) LoadLedger();
            if (!_ledgerAvailable) throw new IOException(_lastError);
            _observed.Clear();
            _failed.Clear();
            _scanError = null;
            var cts = new CancellationTokenSource();
            _cts = cts;
            var previous = _loop;
            _loop = Task.Run(async () =>
            {
                try
                {
                    await previous.ConfigureAwait(false);
                    while (!cts.IsCancellationRequested)
                    {
                        ScanPendingNow(DateTime.UtcNow, cts.Token);
                        await Task.Delay(1000, cts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                finally
                {
                    lock (_sync) if (_cts == cts) _cts = null;
                    cts.Dispose();
                }
            });
        }
        LogMessage?.Invoke("已启动目录监控。");
    }

    public void Stop()
    {
        lock (_sync) _cts?.Cancel();
    }

    public IReadOnlyList<string> ScanPendingNow(DateTime nowUtc) => ScanPendingNow(nowUtc, CancellationToken.None);

    private IReadOnlyList<string> ScanPendingNow(DateTime nowUtc, CancellationToken token)
    {
        lock (_scanSync)
        {
            var ready = new List<string>();
            var options = Options;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!_ledgerAvailable || string.IsNullOrWhiteSpace(options.SourceDirectory)) return ready;
            _scanError = null;
            try
            {
                AutomationFileSafety.ValidateDirectory(options.SourceDirectory);
                foreach (var file in Directory.EnumerateFiles(options.SourceDirectory))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (!_archiveService.IsSupportedFile(file)) continue;
                        // A temporarily locked file is still present. Retain its
                        // previous observation until we can compare its version.
                        seen.Add(file);
                        var candidate = CandidateArchive.Inspect(file, token);
                        if (candidate is null) continue;
                        var key = Fingerprint(candidate, options);
                        lock (_sync)
                        {
                            if (_disposed || !ReferenceEquals(_options, options)) return ready;
                            if (AlreadyProcessed(key) || _claimed.ContainsKey(key)) continue;
                            // Do not enqueue a failing or canceled job every second. It can
                            // be retried from the task list, by restarting, or after a change.
                            if (token.CanBeCanceled && _failed.ContainsKey(key)) continue;
                            if (!_observed.TryGetValue(candidate.Path, out var observed) || observed.Fingerprint != key)
                            {
                                _observed[candidate.Path] = (key, nowUtc);
                                continue;
                            }
                            if ((nowUtc - observed.Since).TotalSeconds < options.SettleSeconds) continue;
                        }

                        using var probe = candidate.OpenStable(token);
                        lock (_sync)
                        {
                            token.ThrowIfCancellationRequested();
                            if (_disposed || !ReferenceEquals(_options, options)) return ready;
                            if (_processed.Contains(key) || _claimed.ContainsKey(key)) continue;
                            var claim = new WorkflowArchiveClaim(candidate, options, key);
                            _claimed.Add(key, claim);
                            _failed.Remove(key);
                            try
                            {
                                if (ClaimReady is { } dispatch) dispatch(claim);
                                else ArchiveReady?.Invoke(file);
                                ready.Add(file);
                            }
                            catch
                            {
                                _claimed.Remove(key);
                                _observed.Remove(file);
                                throw;
                            }
                        }
                    }
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or AccessViolationException))
                    {
                        // One writer, malformed volume set or rejected job must not starve siblings.
                        ScanError($"暂时无法处理 {Path.GetFileName(file)}。{ex.Message}");
                    }
                }

                lock (_sync)
                {
                    if (ReferenceEquals(_options, options))
                    {
                        foreach (var path in _observed.Keys.Where(path => !seen.Contains(path)).ToArray())
                            _observed.Remove(path);
                        SaveLedgerChanges();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ArchiveServiceException)
            {
                ScanError("目录扫描失败。" + ex.Message);
            }
            return ready;
        }
    }

    public void Complete(WorkflowArchiveClaim claim, bool succeeded)
    {
        lock (_sync)
        {
            // A manual retry keeps the original task identity. If a newer dispatch
            // replaced it, the old callback must not complete or release that job.
            var active = _claimed.GetValueOrDefault(claim.Key);
            if (!ReferenceEquals(active ?? _failed.GetValueOrDefault(claim.Key), claim)) return;
            _claimed.Remove(claim.Key);
            if (_observed.TryGetValue(claim.Path, out var value) && value.Fingerprint == claim.Key)
                _observed.Remove(claim.Path);
            if (!succeeded)
            {
                _failed[claim.Key] = claim;
                return;
            }
            _failed.Remove(claim.Key);
            if (!_processed.Add(claim.Key)) return;
            _ledgerChanges.Add((null, claim.Key));
            SaveLedgerChanges();
        }
    }

    // All history operations run under _sync. Upgrade an old record once, on
    // its first matching observation, without dispatching the same job again.
    private bool AlreadyProcessed(string key)
    {
        if (_processed.Contains(key)) return true;
        var legacy = key[..key.LastIndexOf('|')];
        if (!_processed.Contains(legacy)) return false;
        UpgradeKey(legacy, key);
        return true;
    }

    private void UpgradeKey(string legacy, string key)
    {
        _processed.Remove(legacy);
        _processed.Add(key);
        _ledgerChanges.Add((legacy, key));
    }

    private void SaveLedgerChanges()
    {
        if (_ledgerChanges.Count == 0) return;
        try
        {
            // Batch a whole scan's migrations. Apply changes to fresh records
            // so a second monitor cannot resurrect an obsolete metadata key.
            using var transaction = AutomationStateFile.Acquire(_stateFile);
            var current = new HashSet<string>(ReadLedger(), StringComparer.OrdinalIgnoreCase);
            foreach (var (oldKey, key) in _ledgerChanges)
                if (oldKey is null || current.Remove(oldKey)) current.Add(key);
            AutomationStateFile.Write(_stateFile, current);
            _processed.Clear();
            _processed.UnionWith(current);
            _ledgerChanges.Clear();
            _lastError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            // Retain pending changes for the next scan without re-running jobs.
            Error("无法保存工作流处理记录。" + ex.Message);
        }
    }

    // For synchronous, direct ScanPendingNow callers only. Event-driven consumers
    // must complete the actual claim and never resolve ownership by path.
    public void MarkProcessed(string path)
    {
        lock (_sync)
        {
            if (ClaimReady is not null) return;
            var matches = _claimed.Values.Where(c => StringComparer.OrdinalIgnoreCase.Equals(c.Path, path)).Take(2).ToList();
            if (matches.Count == 1) Complete(matches[0], succeeded: true);
        }
    }

    public bool IsAlreadyProcessed(string path)
    {
        if (!File.Exists(path) || CandidateArchive.Inspect(path) is not { } source) return false;
        lock (_sync)
        {
            var done = AlreadyProcessed(Fingerprint(source, _options));
            SaveLedgerChanges();
            return done;
        }
    }

    private static string Fingerprint(CandidateArchive source, WorkflowOptions options) =>
        FormattableString.Invariant($"{source.Path}|{source.SizeBytes}|{source.ModifiedUtc.Ticks}|{source.VolumeFingerprint}|{OutputLockRegistry.NormalizePath(options.OutputDirectory)}|{source.SourceVersion}");

    public void Dispose()
    {
        Task loop;
        lock (_sync)
        {
            _disposed = true;
            Stop();
            loop = _loop;
        }
        // The callback itself may stop and dispose the scanner.
        if (!Monitor.IsEntered(_scanSync)) loop.GetAwaiter().GetResult();
    }
}
