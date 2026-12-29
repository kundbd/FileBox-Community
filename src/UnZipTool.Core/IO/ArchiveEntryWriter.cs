using System.Buffers;
using System.IO;
using ICSharpCode.SharpZipLib.Checksum;
using SharpCompress.Common;

namespace UnZipTool.Core.IO;

/// <summary>Publish only a completely decoded and verified entry; failures preserve an existing target.</summary>
internal static class ArchiveEntryWriter
{
    public static void Write(IEntry entry, Func<Stream> openInput, string destination,
        CancellationToken token, bool checkZipCrc = false, bool overwriteExisting = true,
        ArchiveOutputTarget? approved = null)
        => WriteCheckedStream(openInput, destination, token, overwriteExisting, entry.Size, entry.LastModifiedTime,
            checkZipCrc && !(entry.IsEncrypted && entry.Crc == 0) ? unchecked((uint)entry.Crc) : null,
            approved: approved);

    public static void WriteStream(Func<Stream> openInput, string destination,
        CancellationToken token, long expectedSize = -1, DateTime? modifiedTime = null,
        uint? expectedCrc = null, Action<long>? bytesCopied = null)
        => WriteCheckedStream(openInput, destination, token, true, expectedSize, modifiedTime, expectedCrc, bytesCopied);

    internal static void WriteCheckedStream(Func<Stream> openInput, string destination, CancellationToken token,
        bool overwriteExisting, long expectedSize = -1, DateTime? modifiedTime = null, uint? expectedCrc = null,
        Action<long>? bytesCopied = null, ArchiveOutputTarget? approved = null)
    {
        var diagnostics = ArchiveWriteDiagnostics.Current;
        var closePipeline = ArchiveClosePipeline.Current;
        closePipeline?.BeforeWrite();
        var fullTarget = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(fullTarget)!;
        var basename = Path.GetFileName(fullTarget);
        ArchivePathGuard.Validate(directory, basename, null);
        using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.DirectoryCreate))
            Directory.CreateDirectory(directory);
        var target = ArchiveOutputTarget.Capture(fullTarget, overwriteExisting);
        if (approved is { } snapshot && target != snapshot)
            throw new Exceptions.ArchiveDestinationConflictException(fullTarget);
        var pending = Path.Combine(directory, ".filebox-pending-" + Guid.NewGuid().ToString("N"));
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        var expansion = ArchiveExpansionBudget.Current;
        bool transferred = false;
        string? identity = null;
        Exception? operationFailure = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var crc = new Crc32();
            long written = 0;
            FileStream? output = null;
            try
            {
                Stream input;
                using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.InputOpen))
                    input = openInput();
                try
                {
                    using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.FileCreate))
                        output = new FileStream(pending, FileMode.CreateNew, FileAccess.ReadWrite,
                            FileShare.None, 64 * 1024, FileOptions.SequentialScan);
                    int count;
                    while (true)
                    {
                        using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.ReadDecode))
                            count = input.Read(buffer, 0, buffer.Length);
                        if (count == 0) break;
                        using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.CheckContent))
                        {
                            token.ThrowIfCancellationRequested();
                            written = checked(written + count);
                            if (expectedSize >= 0 && written > expectedSize)
                                throw new IOException("解压内容超过条目声明大小，已停止解压。");
                            expansion?.Consume(count);
                            if (expectedCrc.HasValue)
                                crc.Update(new ArraySegment<byte>(buffer, 0, count));
                        }
                        using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.WriteBuffer))
                            output.Write(buffer, 0, count);
                        using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.ProgressCallback))
                            bytesCopied?.Invoke(written);
                    }
                }
                finally
                {
                    // Decoder disposal/authentication must succeed before metadata or publishing.
                    using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.DecoderClose))
                        input?.Dispose();
                }

                if (expectedSize >= 0 && written != expectedSize)
                    throw new IOException("解压内容与条目声明大小不符，文件可能已损坏。");
                if (expectedCrc.HasValue && unchecked((uint)crc.Value) != expectedCrc.Value)
                    throw new IOException("ZIP 内容校验失败，文件可能已损坏。");

                if (modifiedTime is { } modified)
                {
                    // SafeFileHandle flushes the stream's buffer before setting metadata.
                    // Reuse the owned temporary file handle instead of reopening its path.
                    Microsoft.Win32.SafeHandles.SafeFileHandle handle;
                    using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.FlushBuffer))
                        handle = output.SafeFileHandle;
                    using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.Metadata))
                        File.SetLastWriteTime(handle, modified);
                }
                if (closePipeline is not null)
                {
                    // Only closing an already verified/flushed owned output can leave the caller.
                    if (modifiedTime is null)
                        using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.FlushBuffer)) output.Flush();
                    closePipeline.Transfer(output, pending, target, token);
                    transferred = true;
                    output = null;
                }
            }
            finally
            {
                if (output is not null)
                    using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.OutputClose))
                        identity = FileIdentity.CloseAndCapture(output);
            }

            if (transferred) return;
            token.ThrowIfCancellationRequested();
            using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.Publish))
                target.Publish(pending, identity ?? throw new IOException("未能确认临时文件的身份。"));
            identity = null;
        }
        catch (Exception error)
        {
            operationFailure = error;
            // A preparation error aborts every unpublished entry in this operation.
            closePipeline?.Dispose();
            throw;
        }
        finally
        {
            using var measurement = diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.Cleanup);
            ArrayPool<byte>.Shared.Return(buffer);
            if (!transferred && identity is not null)
            {
                try
                {
                    CleanupPending(pending, identity);
                }
                catch (Exception cleanupError) when (operationFailure is not null && cleanupError is IOException or UnauthorizedAccessException)
                {
                    operationFailure.Data["FileboxPendingCleanupBlocked"] = true;
                    operationFailure.Data["FileboxPendingCleanupError"] = cleanupError.Message;
                }
            }
        }
    }

    // A replaced parent or file is not ours to clean up.
    private static void CleanupPending(string pending, string identity)
    {
        if (File.Exists(pending)) StagedFiles.RemoveUnchangedFile(pending, identity);
    }

    public static void WriteToDirectory(IEntry entry, Func<Stream> openInput, string directory,
        CancellationToken token, ArchiveExtractionPlan plan, bool checkZipCrc = false)
    {
        ArchivePathGuard.Validate(directory, entry.Key, entry.LinkTarget);
        var approved = plan.ApprovedReplacement(entry);
        Write(entry, openInput,
            Path.Combine(directory, entry.Key!.Replace('/', Path.DirectorySeparatorChar)),
            token, checkZipCrc, overwriteExisting: approved.HasValue, approved: approved);
    }
}
