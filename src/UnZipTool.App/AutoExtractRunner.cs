using System.IO;
using UnZipTool.Core.IO;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;

namespace UnZipTool.App;

/// <summary>Failed 包含扫描及记录错误，确保无人值守执行返回非零退出码。</summary>
internal readonly record struct AutoExtractSummary(
    int Scanned,
    int Pending,
    int Succeeded,
    int Failed,
    int Skipped,
    int DirectoryErrors = 0,
    int FileScanErrors = 0,
    int StateErrors = 0,
    string? LastError = null)
{
    public int ArchiveFailures => Failed - DirectoryErrors - FileScanErrors - StateErrors;
    public int Processed => Succeeded + ArchiveFailures;
    public bool HasProblems => Failed > 0 || Skipped > 0;
}

/// <summary>逐包提交。已提交的结果及时记账，取消或失败保留源包。</summary>
internal static class AutoExtractRunner
{
    private static int _activeRuns;
    public static bool IsRunning => Volatile.Read(ref _activeRuns) != 0;

    public static AutoExtractSummary Run() => Run(default);

    public static AutoExtractSummary Run(CancellationToken token)
    {
        Interlocked.Increment(ref _activeRuns);
        try { return RunCore(token, null); }
        finally { Interlocked.Decrement(ref _activeRuns); }
    }

    // Count the run before it is submitted to the thread pool so the window cannot
    // accept an exit between the click and the worker's first instruction.
    public static async Task<AutoExtractSummary> RunAsync(AutoExtractOptions options, CancellationToken token)
    {
        Interlocked.Increment(ref _activeRuns);
        try { return await Task.Run(() => RunCore(token, options), token).ConfigureAwait(false); }
        finally { Interlocked.Decrement(ref _activeRuns); }
    }

    private static AutoExtractSummary RunCore(CancellationToken token, AutoExtractOptions? snapshot)
    {
        int pending = 0, succeeded = 0, failed = 0, skipped = 0;
        int directoryErrors = 0, fileScanErrors = 0, stateErrors = 0;
        string? lastError = null;
        var candidates = new List<CandidateArchive>();
        void Report(string message)
        {
            lastError = message;
            AutoExtractStore.Log(message);
        }

        try
        {
            token.ThrowIfCancellationRequested();
            using var run = AutoExtractStore.BeginRun();
            var options = snapshot ?? AutoExtractStore.LoadOptions();
            try { options.Validate(); }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                directoryErrors++;
                Report("目录或安全设置无效。" + ex.Message);
                return Summary();
            }

            var service = new ArchiveService(overwriteExisting: false, requireAllSelected: true);
            try
            {
                foreach (var path in Directory.EnumerateFiles(options.SourceDirectory))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (service.IsSupportedFile(path) && CandidateArchive.Inspect(path, token) is { } candidate)
                            candidates.Add(candidate);
                    }
                    catch (Exception ex) when (IsRecoverable(ex))
                    {
                        fileScanErrors++;
                        Report($"扫描文件失败。{Path.GetFileName(path)}，{ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                directoryErrors++;
                Report("扫描目录失败。" + ex.Message);
            }

            token.ThrowIfCancellationRequested();
            var processed = AutoExtractStore.LoadForScan(candidates, options.OutputDirectory, token);
            var work = AutoExtractPlanner.SelectPending(candidates, processed, DateTime.UtcNow, options);
            pending = work.Count;
            if (pending == 0) return Summary();
            AutoExtractStore.Log($"扫描到 {candidates.Count} 个压缩包，本轮需处理 {pending} 个。");

            foreach (var candidate in work)
            {
                token.ThrowIfCancellationRequested();
                var fileName = Path.GetFileName(candidate.Path);
                try
                {
                    using var stable = candidate.OpenStable(token);
                    using var limits = ArchiveReadLimits.Begin(options.MaxExpandedBytes, token);
                    long expanded = 0;
                    foreach (var entry in service.OpenArchive(candidate.Path))
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry.IsEncrypted || entry.Size < 0)
                            throw new IOException("无法自动解压加密或尺寸无效的压缩包。");
                        if (entry.Size > options.MaxExpandedBytes - expanded)
                            throw new ArchiveExpansionLimitException(options.MaxExpandedBytes);
                        expanded += entry.Size;
                    }

                    var name = ArchiveInput.GetArchiveBaseName(candidate.Path);
                    if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
                        throw new IOException("压缩包名称无法生成安全的输出目录。");
                    var destination = Path.Combine(options.OutputDirectory, name);
                    NewDirectoryExtraction.ExtractAsync(service, candidate.Path, destination,
                        token: token, verify: true, source: candidate).GetAwaiter().GetResult();

                    // A late cancellation cannot undo a successful directory rename.
                    succeeded++;
                    AutoExtractStore.Log($"成功。{fileName} → {destination}");
                }
                catch (ArchiveExpansionLimitException ex)
                {
                    skipped++;
                    Report($"跳过 {fileName}。{ex.Message}");
                    continue;
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    failed++;
                    Report($"解压 {fileName} 失败。{ex.Message}");
                    continue;
                }

                try
                {
                    AutoExtractStore.SaveProcessed([new ProcessedArchive(candidate.Path, candidate.SizeBytes,
                        candidate.ModifiedUtc, DateTime.UtcNow, options.OutputDirectory, candidate.VolumeFingerprint,
                        candidate.SourceVersion)]);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    stateErrors++;
                    Report($"已解压 {fileName}，但处理记录保存失败，本轮已停止。{ex.Message}");
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            AutoExtractStore.Log($"已取消。保留本轮已提交的 {succeeded} 个结果。");
            throw;
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            stateErrors++;
            Report("无法运行智能解压。" + ex.Message);
        }

        var result = Summary();
        AutoExtractStore.Log($"结束。成功 {succeeded}，错误 {result.Failed}，跳过 {skipped}。");
        return result;

        AutoExtractSummary Summary() => new(candidates.Count, pending, succeeded,
            failed + directoryErrors + fileScanErrors + stateErrors, skipped,
            directoryErrors, fileScanErrors, stateErrors, lastError);
    }

    private static bool IsRecoverable(Exception error) =>
        error is not (OutOfMemoryException or OperationCanceledException or AccessViolationException);
}
