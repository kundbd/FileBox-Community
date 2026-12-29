using System.IO;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Core.Automation;

/// <summary>Creates a single archive without replacing a result that appeared during compression.</summary>
public static class NewArchive
{
    public static async Task<ArchiveCreateResult> CreateAsync(IArchiveCreateService service,
        ArchiveCreateOptions options, IProgress<double>? progress = null,
        CancellationToken token = default, bool protectNames = false)
    {
        if (options.IsSplit) throw new ArgumentException("此命令只支持单文件输出。");
        token.ThrowIfCancellationRequested();
        var destination = Path.GetFullPath(options.DestinationPath);
        AutomationFileSafety.RequireNewOutput(destination);
        ArchivePathGuard.ValidateFile(destination);
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!,
            ".filebox-compress-" + Guid.NewGuid().ToString("N") + Path.GetExtension(destination));
        AutomationFileSafety.RequireNewOutput(temporary);
        try
        {
            var staged = options with { DestinationPath = temporary, ApprovedOutputs = OutputApproval.Capture([]) };
            var result = protectNames
                ? await PrivateZip.CreateAsync(staged, progress, token).ConfigureAwait(false)
                : await service.CreateAsync(staged, progress, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            ArchivePathGuard.ValidateFile(temporary);
            AutomationFileSafety.RequireNewOutput(destination);
            File.Move(temporary, destination, overwrite: false);
            return result with { DestinationPath = destination };
        }
        finally
        {
            ArchivePathGuard.DeleteTemporaryFile(temporary);
        }
    }
}
