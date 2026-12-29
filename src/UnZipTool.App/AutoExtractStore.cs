using System.IO;
using System.Text;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Scheduling;

namespace UnZipTool.App;

/// <summary>智能解压的配置、处理记录和日志仅存放在本机用户目录。</summary>
internal static class AutoExtractStore
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);
    internal static string? DataDirectoryOverride { get; set; }
    public static string DataDirectory => DataDirectoryOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FileBox.Community");

    public static string ConfigPath => Path.Combine(DataDirectory, "auto-extract.json");
    public static string StatePath => Path.Combine(DataDirectory, "auto-extract-state.json");
    public static string LogPath => Path.Combine(DataDirectory, "auto-extract.log");

    // The same lock covers background, manual and reset operations in all processes.
    internal static IDisposable BeginRun() => AutomationStateFile.Acquire(StatePath + ".run", wait: false);

    public static AutoExtractOptions LoadOptions() =>
        AutomationStateFile.Read<AutoExtractOptions>(ConfigPath) ?? AutoExtractOptions.Empty;

    public static void SaveOptions(AutoExtractOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        UpdateOptions(_ => options);
    }

    public static AutoExtractOptions UpdateDirectories(string source, string output) =>
        UpdateOptions(previous => previous with { SourceDirectory = source, OutputDirectory = output });

    private static AutoExtractOptions UpdateOptions(Func<AutoExtractOptions, AutoExtractOptions> update)
    {
        using var transaction = AutomationStateFile.Acquire(ConfigPath);
        var previous = LoadOptions();
        var options = update(previous);
        options.Validate();
        options = options with
        {
            SourceDirectory = OutputLockRegistry.NormalizePath(options.SourceDirectory),
            OutputDirectory = OutputLockRegistry.NormalizePath(options.OutputDirectory)
        };
        if (options == previous) return options;
        if (!string.IsNullOrWhiteSpace(previous.OutputDirectory)
            && !StringComparer.OrdinalIgnoreCase.Equals(previous.OutputDirectory, options.OutputDirectory))
        {
            // Bind pre-upgrade records to their original destination before switching.
            using var history = AutomationStateFile.Acquire(StatePath);
            var records = LoadProcessed();
            if (records.Any(p => p.OutputDirectory is null))
            {
                var migrated = records.Select(p => p.OutputDirectory is null
                    ? p with { OutputDirectory = previous.OutputDirectory } : p).ToArray();
                AutomationStateFile.Write(StatePath, migrated);
            }
        }
        AutomationStateFile.Write(ConfigPath, options);
        return options;
    }

    public static IReadOnlyList<ProcessedArchive> LoadProcessed()
    {
        var records = AutomationStateFile.Read<ProcessedArchive[]>(StatePath) ?? [];
        ValidateRecords(records);
        return records;
    }

    private static void ValidateRecords(IReadOnlyList<ProcessedArchive> records)
    {
        if (records.Any(p => p is null || string.IsNullOrWhiteSpace(p.Path) || p.SizeBytes < 0
            || p.SourceVersion is not null && !CandidateArchive.IsVersionDigest(p.SourceVersion)
            || p.VolumeFingerprint is not null && !CandidateArchive.IsVersionDigest(p.VolumeFingerprint)
            || p.OutputDirectory is not null && string.IsNullOrWhiteSpace(p.OutputDirectory)))
            throw new InvalidDataException("智能解压处理记录无效，请检查或重置记录。");
    }

    // An older record cannot tell us which file had these timestamps. Honour
    // that successful run once, then pin its identity before starting new work.
    internal static IReadOnlyList<ProcessedArchive> LoadForScan(
        IReadOnlyList<CandidateArchive> candidates, string outputDirectory, CancellationToken token)
    {
        using var transaction = AutomationStateFile.Acquire(StatePath);
        var records = LoadProcessed();
        if (records.All(record => record.SourceVersion is not null) || candidates.Count == 0)
            return records;

        var byPath = new Dictionary<string, CandidateArchive>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
            byPath.TryAdd(candidate.Path, candidate);

        ProcessedArchive[]? updated = null;
        for (var i = 0; i < records.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var record = records[i];
            if (record.SourceVersion is not null
                || !byPath.TryGetValue(record.Path, out var candidate)
                || candidate.SourceVersion is null
                || record.SizeBytes != candidate.SizeBytes
                || record.ModifiedUtc != candidate.ModifiedUtc
                || record.VolumeFingerprint != candidate.VolumeFingerprint
                || record.OutputDirectory is not null && !StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(record.OutputDirectory), Path.TrimEndingDirectorySeparator(outputDirectory)))
                continue;

            updated ??= records.ToArray();
            updated[i] = record with { SourceVersion = candidate.SourceVersion, OutputDirectory = outputDirectory };
        }

        if (updated is null) return records;
        token.ThrowIfCancellationRequested();
        AutomationStateFile.Write(StatePath, updated);
        return updated;
    }

    public static void SaveProcessed(IReadOnlyList<ProcessedArchive> processed, int keepRecent = 2000)
    {
        ArgumentNullException.ThrowIfNull(processed);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(keepRecent);
        ValidateRecords(processed);
        using var transaction = AutomationStateFile.Acquire(StatePath);
        var trimmed = processed.Concat(LoadProcessed())
            .OrderByDescending(p => p.ExtractedUtc)
            .DistinctBy(p => (p.Path.ToUpperInvariant(), p.SizeBytes, p.ModifiedUtc,
                p.OutputDirectory?.ToUpperInvariant(), p.VolumeFingerprint, p.SourceVersion))
            .Take(keepRecent)
            .ToArray();
        AutomationStateFile.Write(StatePath, trimmed);
    }

    public static void ClearProcessed()
    {
        using var run = BeginRun();
        using var transaction = AutomationStateFile.Acquire(StatePath);
        AutomationStateFile.Validate(StatePath);
        File.Delete(StatePath);
    }

    private const long MaxLogBytes = 512 * 1024;

    public static void Log(string message)
    {
        try
        {
            using var transaction = AutomationStateFile.Acquire(LogPath);
            AutomationStateFile.Validate(LogPath);
            var info = new FileInfo(LogPath);
            if (info.Exists && info.Length >= MaxLogBytes)
            {
                var backup = LogPath + ".1";
                AutomationStateFile.Validate(backup);
                File.Move(LogPath, backup, overwrite: true);
            }
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
            File.AppendAllText(LogPath, line, Utf8WithBom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A log is diagnostic only. Never turn a committed extraction into a retry.
            System.Diagnostics.Trace.TraceWarning("无法追加智能解压日志。{0}", ex.Message);
        }
    }

    public static string ReadRecentLog(int maxLines = 200)
    {
        AutomationStateFile.Validate(LogPath);
        if (!File.Exists(LogPath)) return string.Empty;
        return string.Join(Environment.NewLine, File.ReadLines(LogPath).TakeLast(maxLines));
    }
}
