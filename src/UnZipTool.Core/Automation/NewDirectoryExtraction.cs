using System.IO;
using UnZipTool.Core.IO;
using UnZipTool.Core.Services;

namespace UnZipTool.Core.Automation;

/// <summary>
/// Non-interactive extraction must never merge into existing user files.
/// Stage beside the destination so that the final rename stays on one volume.
/// </summary>
public static class NewDirectoryExtraction
{
    public static Task ExtractAsync(IArchiveService service, string archive, string output,
        string? password = null, CancellationToken token = default, bool verify = false,
        IProgress<double>? progress = null, CandidateArchive? source = null) =>
        ExtractCoreAsync(service, archive, output, password, token, verify, progress, source, null);

    internal static async Task ExtractCoreAsync(IArchiveService service, string archive, string output,
        string? password, CancellationToken token, bool verify, IProgress<double>? progress,
        CandidateArchive? source, Action<string>? validateStaging, Action? onStarting = null)
    {
        token.ThrowIfCancellationRequested();
        using var limits = ArchiveReadLimits.Begin(long.MaxValue, token);
        if (service is ArchiveService)
            service = new ArchiveService(overwriteExisting: false, requireAllSelected: true);
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
        AutomationFileSafety.RequireNewOutput(destination);
        ArchivePathGuard.ValidateFile(destination);
        string parent = Path.GetDirectoryName(destination) ?? throw new IOException("请选择有效的新目录。");
        var staging = Path.Combine(parent, ".filebox-extract-" + Guid.NewGuid().ToString("N"));
        var created = false;
        try
        {
            if (verify)
            {
                await new ArchiveCheckService().CheckAsync(archive, password, token: token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            AutomationFileSafety.RequireNewOutput(staging);
            Directory.CreateDirectory(staging);
            created = true;
            token.ThrowIfCancellationRequested();
            onStarting?.Invoke();
            await service.ExtractToDirectoryAsync(archive, staging, progress, token, password)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            validateStaging?.Invoke(staging);
            source?.EnsureUnchanged(token);
            AutomationFileSafety.RequireNewOutput(destination);
            ArchivePathGuard.ValidateRoot(staging);
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            created = false;
        }
        finally
        {
            if (created && Directory.Exists(staging))
            {
                ArchivePathGuard.ValidateRoot(staging);
                Directory.Delete(staging, recursive: true);
            }
        }
    }
}
