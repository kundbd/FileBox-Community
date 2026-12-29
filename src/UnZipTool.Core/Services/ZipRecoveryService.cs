using System.IO;
using System.Text.Json;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;
using UnZipTool.Core.IO;
using UnZipTool.Core.Exceptions;

namespace UnZipTool.Core.Services;

public sealed record RecoveryIssue(string Entry, string Reason);
public sealed record ZipRecoveryResult(int Files, long Bytes, IReadOnlyList<RecoveryIssue> Issues, bool UsedLocalHeaders)
{
    public string Describe() => $"已恢复 {Files} 个校验成功的文件；{Issues.Count} 项未能恢复。详细结果见 recovery-report.json。原包未修改。";
}

public sealed class ZipRecoveryService
{
    public Task<ZipRecoveryResult> RecoverAsync(string path, string destination, string? password = null,
        IProgress<double>? progress = null, CancellationToken token = default, long maxBytes = long.MaxValue) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("当前只支持普通 ZIP 的尽力恢复；分卷请先集齐并检查。");
        if (PrivateZip.IsPrivate(path)) throw new InvalidOperationException("文件名保护包必须先通过外层加密认证，不支持绕过认证恢复。");
        var budget = ArchiveExpansionBudget.ForLength(new FileInfo(path).Length);
        var dest = Path.GetFullPath(destination);
        if (Directory.Exists(dest) || File.Exists(dest)) throw new IOException("恢复目录必须是尚不存在的新目录，避免覆盖文件。");
        ArchivePathGuard.ValidateRoot(dest);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var stage = Path.Combine(Path.GetDirectoryName(dest)!, $".filebox-recovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        var issues = new List<RecoveryIssue>(); var files = 0; long bytes = 0; var fallback = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "recovery-report.json" };
        void ReadFile(ZipEntry entry, Stream input)
        {
            token.ThrowIfCancellationRequested();
            ArchivePathGuard.Validate(stage, entry.Name, ((entry.ExternalFileAttributes >> 16) & 0xF000) == 0xA000 ? "link" : null);
            budget.CheckDeclared(entry.Size);
            var name = entry.Name.Replace('\\', '/');
            if (!seen.Add(name)) throw new IOException("名称重复或占用恢复报告名称。");
            var target = Path.Combine(stage, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var pending = Path.Combine(stage, ".pending-" + Guid.NewGuid().ToString("N"));
            try
            {
                var crc = new Crc32(); long length = 0; var buffer = new byte[65536]; int n;
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
                {
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested(); length = checked(length + n);
                        budget.Consume(n);
                        if (length > maxBytes - bytes) throw new IOException("恢复数据超过指定的安全上限。");
                        crc.Update(new ArraySegment<byte>(buffer, 0, n)); output.Write(buffer, 0, n);
                    }
                }
                if (entry.Size < 0 || length != entry.Size || (entry.AESKeySize == 0 || entry.Crc != 0) && (entry.Crc < 0 || crc.Value != entry.Crc))
                    throw new InvalidDataException("大小或校验值不匹配，未保留此文件。");
                token.ThrowIfCancellationRequested();
                ArchivePathGuard.ValidateFile(target);
                File.Move(pending, target);
                files++;
                bytes = checked(bytes + length);
            }
            finally { ArchivePathGuard.DeleteTemporaryFile(pending); }
        }
        try
        {
            ZipFile? archive = null;
            try { archive = new ZipFile(path, ArchiveTextEncoding.CreateZipCodec()) { Password = password }; }
            catch (ZipException) { fallback = true; }
            if (archive is not null)
            {
                using (archive)
                {
                    if (archive.Cast<ZipEntry>().Any(e => e.IsCrypted) && string.IsNullOrEmpty(password)) throw new ArchiveEncryptedException(path);
                    foreach (ZipEntry entry in archive)
                    {
                        token.ThrowIfCancellationRequested(); if (!entry.IsFile) continue;
                        try { using var input = archive.GetInputStream(entry); ReadFile(entry, input); }
                        catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException)
                        { issues.Add(new(entry.Name, e.Message)); }
                        progress?.Report(Math.Min(99, 99.0 * (files + issues.Count) / Math.Max(1, archive.Count)));
                    }
                }
            }
            else
            {
                using var input = new ZipInputStream(File.OpenRead(path), ArchiveTextEncoding.CreateZipCodec()) { Password = password };
                try
                {
                    ZipEntry? entry;
                    while ((entry = input.GetNextEntry()) is not null)
                    {
                        token.ThrowIfCancellationRequested(); if (!entry.IsFile) continue;
                        if (entry.IsCrypted && string.IsNullOrEmpty(password)) throw new ArchiveEncryptedException(path);
                        if (entry.AESKeySize != 0) { issues.Add(new(entry.Name, "中央目录损坏的 AES 条目暂不支持恢复。")); break; }
                        try { ReadFile(entry, input); }
                        catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException)
                        { issues.Add(new(entry.Name, e.Message)); }
                    }
                }
                catch (ArchiveEncryptedException) { throw; }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) when (e is not OutOfMemoryException)
                { issues.Add(new("（后续数据）", "顺序读取停止：" + e.Message)); }
            }
            if (fallback && files == 0 && issues.Count == 0) issues.Add(new("（整个文件）", "未找到可校验的 ZIP 文件条目。"));
            var result = new ZipRecoveryResult(files, bytes, issues, fallback);
            token.ThrowIfCancellationRequested();
            var report = Path.Combine(stage, "recovery-report.json");
            ArchivePathGuard.ValidateFile(report);
            using (var output = new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, result, new JsonSerializerOptions { WriteIndented = true });
            ArchivePathGuard.ValidateRoot(dest); Directory.Move(stage, dest); progress?.Report(100); return result;
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                ArchivePathGuard.ValidateRoot(stage);
                Directory.Delete(stage, true);
            }
        }
    }, token);
}
