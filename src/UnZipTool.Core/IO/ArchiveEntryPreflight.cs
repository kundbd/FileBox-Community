using System.IO;
using System.Runtime.ExceptionServices;
using SharpCompress.Common;

namespace UnZipTool.Core.IO;

/// <summary>Bounded read-only entry preflight. Decoders and writes stay on their existing thread.</summary>
internal static class ArchiveEntryPreflight
{
    private const int BatchSize = 32;

    public static void Validate(string root,
        IEnumerable<(string? Key, string? LinkTarget, long Size)> entries,
        CancellationToken token, int requestedDegree = 0)
        => ValidateTargets(root, entries.Select(e => (e.Key, e.LinkTarget, e.Size, (bool?)null)),
            token, true, null, requestedDegree);

    internal static void ValidateTargets(string root,
        IEnumerable<(string? Key, string? LinkTarget, long Size, bool? Directory)> entries,
        CancellationToken token, bool overwriteExisting, Action<string>? onExistingFile, int requestedDegree = 0)
    {
        token.ThrowIfCancellationRequested();
        var budget = ArchiveExpansionBudget.Current; // CheckDeclared is read-only; never call Consume here.
        int? degree = null; // Do not query the volume for a small archive that cannot use parallelism.
        var batch = new (string? Key, string? LinkTarget, long Size, bool? Directory)[BatchSize];
        var existing = new bool[BatchSize];
        var failures = new Exception?[BatchSize];
        var targets = new string?[BatchSize];
        var preparationTicks = new long[BatchSize];
        var diagnostics = ArchiveWriteDiagnostics.Current;
        using var enumerator = entries.GetEnumerator();
        while (true)
        {
            var count = 0;
            ExceptionDispatchInfo? enumerationFailure = null;
            try
            {
                while (count < BatchSize)
                {
                    token.ThrowIfCancellationRequested();
                    if (!enumerator.MoveNext()) break;
                    var descriptor = enumerator.Current;
                    batch[count] = descriptor;
                    count++;
                }
            }
            catch (Exception error)
            {
                // Preserve an earlier unsafe entry even if reading a later descriptor fails.
                enumerationFailure = ExceptionDispatchInfo.Capture(error);
            }

            token.ThrowIfCancellationRequested();
            if (count == BatchSize) degree ??= SelectDegree(root, requestedDegree);
            if (count < BatchSize || degree == 1)
            {
                for (var index = 0; index < count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = batch[index];
                    if (ArchivePathGuard.ValidateTarget(root, entry.Key, entry.LinkTarget, entry.Directory, overwriteExisting))
                        onExistingFile?.Invoke(entry.Key!);
                    budget?.CheckDeclared(entry.Size);
                }
            }
            else
            {
                // Snapshot enumeration and property reads have already finished on the caller thread.
                Array.Clear(failures);
                // Normalize and validate syntax on the caller. Workers only perform fresh physical checks.
                for (var index = 0; index < count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var started = diagnostics is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                    try { targets[index] = ArchivePathGuard.Prepare(root, batch[index].Key, batch[index].LinkTarget); }
                    catch (Exception error) { failures[index] = error; }
                    finally
                    {
                        preparationTicks[index] = diagnostics is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp() - started;
                        if (failures[index] is not null)
                            diagnostics?.Record(ArchiveWriteDiagnostics.Stage.PathValidation, preparationTicks[index], false, null, null);
                    }
                }
                Parallel.For(0, count, new ParallelOptions
                {
                    MaxDegreeOfParallelism = degree!.Value,
                    CancellationToken = token
                }, index =>
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        if (failures[index] is not null) return;
                        existing[index] = ArchivePathGuard.ValidatePrepared(targets[index]!, preparationTicks[index],
                            diagnostics, batch[index].Directory, overwriteExisting);
                        budget?.CheckDeclared(batch[index].Size);
                    }
                    catch (Exception error) { failures[index] = error; }
                });
                token.ThrowIfCancellationRequested();
                // Parallel.For has joined workers. Throw the same first input error, without AggregateException.
                for (var index = 0; index < count; index++)
                {
                    if (failures[index] is { } error) ExceptionDispatchInfo.Capture(error).Throw();
                    if (existing[index]) onExistingFile?.Invoke(batch[index].Key!);
                }
            }

            enumerationFailure?.Throw();
            if (count < BatchSize) return;
        }
    }

    // Filesystem policy is a performance hint, never a substitute for fresh ancestry validation.
    // Real-path measurements support NTFS only; exFAT/unknown/remote volumes remain serial.
    internal static int SelectDegree(string root, int requestedDegree)
    {
        if (!OperatingSystem.IsWindows()) return 1;
        var maximum = Math.Max(1, Math.Min(2, Environment.ProcessorCount - 1));
        if (maximum == 1 || requestedDegree != 0) return Math.Clamp(requestedDegree, 1, maximum);
        try
        {
            var volume = Path.GetPathRoot(Path.GetFullPath(root));
            return string.Equals(new DriveInfo(volume!).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase) ? maximum : 1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 1; // An unknown volume is not assumed fast or safe; normal path validation still runs.
        }
    }

}

/// <summary>
/// Validate names before any output is published. Selection uses exact archive
/// spelling, while conflicts use Windows case and separator rules. Keep a set of
/// the actual selected members so a sequential decoder cannot silently skip one.
/// </summary>
internal sealed class ArchiveExtractionPlan
{
    private readonly HashSet<string>? _wanted;
    private readonly HashSet<string>? _watched;
    private readonly HashSet<string> _parents = new(StringComparer.OrdinalIgnoreCase);
    private readonly ArchiveNameIndex _index = new(reading: true);
    private readonly HashSet<string> _remaining = new(StringComparer.Ordinal);
    private readonly HashSet<string> _directories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ArchiveOutputTarget> _replacements = new(StringComparer.Ordinal);
    public int FileCount => _remaining.Count;
    public bool IsSelection => _wanted is not null;

    public ArchiveExtractionPlan(HashSet<string>? wanted = null)
    {
        _wanted = wanted;
        if (wanted is null) return;
        _watched = new(StringComparer.OrdinalIgnoreCase);
        foreach (var name in wanted)
        {
            var key = Canonical(name);
            _watched.Add(key);
            for (var slash = key.LastIndexOf('/'); slash > 0; slash = key.LastIndexOf('/', slash - 1))
                if (!_parents.Add(key[..slash])) break;
        }
    }

    private static string Canonical(string name)
    {
        // ArchivePathGuard checks the unmodified path, including every "..".
        // Treat "./", both separators and repeated separators like Windows.
        var key = name.Replace('\\', '/').TrimEnd('/');
        if (key.Contains("//", StringComparison.Ordinal) || key.StartsWith("./", StringComparison.Ordinal)
            || key.Contains("/./", StringComparison.Ordinal) || key.EndsWith("/.", StringComparison.Ordinal))
            return string.Join('/', key.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "."));
        return key;
    }

    private bool AffectsSelection(string key, bool directory)
    {
        if (_watched is null || _watched.Contains(key) || !directory && _parents.Contains(key)) return true;
        for (var slash = key.LastIndexOf('/'); slash > 0; slash = key.LastIndexOf('/', slash - 1))
            if (_watched.Contains(key[..slash])) return true;
        return false;
    }

    public bool Wants(string? name) => name is not null && (_wanted is null || _wanted.Contains(name));

    public void Observe(string? name, bool directory)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new IOException("压缩包包含空文件名。");
        var key = Canonical(name);
        if (!AffectsSelection(key, directory)) return;
        _index.Reserve(key, directory);
        if (!Wants(name)) return;
        if (directory) _directories.Add(name);
        else _remaining.Add(name);
    }

    public static ArchiveExtractionPlan Inspect(string root, IEnumerable<IEntry> entries,
        HashSet<string>? wanted, CancellationToken token, bool overwriteExisting, bool matchDestinations = true,
        OutputApproval? approved = null)
    {
        var plan = new ArchiveExtractionPlan(wanted);
        ArchiveEntryPreflight.ValidateTargets(root, Descriptors(), token, overwriteExisting, name =>
        {
            var fullPath = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            var existing = ArchiveOutputTarget.Capture(fullPath);
            if (!existing.Length.HasValue) throw new Exceptions.ArchiveDestinationConflictException(fullPath);
            approved?.Verify(existing);
            plan._replacements[name] = existing;
        });
        return plan;

        IEnumerable<(string? Key, string? LinkTarget, long Size, bool? Directory)> Descriptors()
        {
            long declared = 0;
            var budget = ArchiveExpansionBudget.Current;
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                var name = entry.Key;
                var isDirectory = entry.IsDirectory;
                // A TAR may include the destination itself as "./". It has no
                // additional directory to create. Never exempt a link.
                if (isDirectory && entry.LinkTarget is null && name is "." or "./" or @".\") continue;
                var chosen = plan.Wants(name);
                var size = entry.Size;
                yield return (name, entry.LinkTarget, size, matchDestinations && chosen ? isDirectory : null);
                plan.Observe(name, isDirectory);
                if (chosen && !isDirectory && size > 0)
                {
                    if (size > long.MaxValue - declared) throw new IOException("归档声明的解压总大小溢出。");
                    declared += size;
                    budget?.CheckDeclared(declared);
                }
            }
        }
    }

    public void RequireAllSelected(string archivePath)
    {
        if (_wanted is null) return;
        foreach (var key in _wanted)
            if (!_remaining.Contains(key) && !_directories.Contains(key))
                throw new Exceptions.ArchiveEntryNotFoundException(archivePath, key);
    }

    public ArchiveOutputTarget? ApprovedReplacement(IEntry entry)
        => _replacements.TryGetValue(entry.Key!, out var existing) ? existing : null;

    public void CreateDirectories(string root, CancellationToken token)
    {
        foreach (var name in _directories)
        {
            token.ThrowIfCancellationRequested();
            ArchivePathGuard.Validate(root, name, null);
            Directory.CreateDirectory(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
        }
    }

    public bool BeginFile(IEntry entry)
    {
        if (entry.IsDirectory) return false;
        if (string.IsNullOrWhiteSpace(entry.Key)) throw new InvalidDataException("归档中出现了缺少名称的文件。");
        if (!Wants(entry.Key)) return false;
        if (!_remaining.Remove(entry.Key))
            throw new InvalidDataException("解码结果与包内目录不符，出现重复或意外条目。");
        return true;
    }

    public void EnsureComplete()
    {
        if (_remaining.Count != 0)
            throw new InvalidDataException("归档读取提前结束，部分文件未能解压。");
    }
}
