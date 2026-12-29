using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class EngineStandaloneStreamTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-stream-" + Guid.NewGuid().ToString("N"));
    private const string Xz = "/Td6WFoAAAFpIt42AgAhAQAAAAA3J5fWAQAiRklMRUJPWCBzdGFuZGFsb25lIHN0cmVhbSBmaXh0dXJlLgoAAHNkGUQAATcjbWTmEpBCmQ0BAAAAAAFZWg==";
    private const string Bz = "QlpoOTFBWSZTWYRJArsAAAPXgAAQQAETJIBAJyeeQCAAMUAAAwBqADQA0aMyVhEoTIqWl3YMY1pRn6UB4I1Pi7kinChIQiSBXYA=";
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("FILEBOX standalone stream fixture.\n");

    private static byte[] NamelessGzip(byte[] bytes)
    {
        using var payload = new MemoryStream();
        using (var stream = new GZipStream(payload, CompressionMode.Compress, leaveOpen: true))
            stream.Write(bytes);
        return payload.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamelessGzip_DerivesNameAndHonorsExactBudgetOnRetry(bool emptyNameField)
    {
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, "payload.txt.gz");
        var payload = new byte[64];
        var bytes = NamelessGzip(payload);
        Assert.Equal(0, bytes[3] & 8);
        if (emptyNameField)
        {
            // FEXTRA (one empty subfield) followed by the empty FNAME string.
            bytes[3] |= 0x0c;
            bytes = [.. bytes[..10], 4, 0, 0x54, 0x45, 0, 0, 0, .. bytes[10..]];
        }
        File.WriteAllBytes(archive, bytes);
        var service = new ArchiveService(overwriteExisting: false, requireAllSelected: true);
        var destination = Path.Combine(_root, "all");
        using (ArchiveReadLimits.Begin(8))
        {
            Assert.Throws<ArchiveExpansionLimitException>(() => service.OpenArchive(archive));
            await Assert.ThrowsAsync<ArchiveExpansionLimitException>(() =>
                service.ExtractToDirectoryAsync(archive, destination));
            Assert.Empty(Directory.GetFiles(destination));
        }
        Assert.Equal(bytes, File.ReadAllBytes(archive));

        using (ArchiveReadLimits.Begin(payload.Length))
        {
            var entry = Assert.Single(service.OpenArchive(archive));
            Assert.Equal("payload.txt", entry.FileName);
            Assert.Equal(payload.Length, entry.Size);
            var check = await new ArchiveCheckService().CheckAsync(archive);
            Assert.Equal(1, check.Files);
            Assert.Equal(payload.Length, check.Bytes);
            Assert.Equal(payload, (await SafeArchivePreview.ReadAsync(archive, entry.FileName)).Data);
            await service.ExtractToDirectoryAsync(archive, destination);
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(destination, entry.FileName)));
            await service.ExtractEntryAsync(archive, entry.FileName, Path.Combine(_root, "single"));
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(_root, "single")));
            var selected = Path.Combine(_root, "selected");
            await service.ExtractEntriesAsync(archive, selected, [entry.FileName]);
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(selected, entry.FileName)));
        }
        Assert.Equal(bytes, File.ReadAllBytes(archive));
    }

    [Fact]
    public async Task NamelessGzip_ConcatenatedMembersKeepEveryByte()
    {
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, "拼接文件.txt.GZ");
        File.WriteAllBytes(archive, [.. NamelessGzip("one"u8.ToArray()), .. NamelessGzip("two"u8.ToArray())]);
        var engine = new ArchiveService(overwriteExisting: false);
        var entry = Assert.Single(engine.OpenArchive(archive));
        Assert.Equal("拼接文件.txt", entry.FileName);
        Assert.Equal(6, entry.Size);
        await engine.ExtractToDirectoryAsync(archive, _root);
        Assert.Equal("onetwo", File.ReadAllText(Path.Combine(_root, entry.FileName)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DamagedNamelessGzip_CannotReplaceAnExistingFile(bool truncated)
    {
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, "payload.txt.gz");
        var data = NamelessGzip(Payload);
        if (truncated) data = data[..^4];
        else data[^8] ^= 0x01;
        File.WriteAllBytes(archive, data);
        var target = Path.Combine(_root, "payload.txt");
        File.WriteAllText(target, "old");
        var service = new ArchiveService(overwriteExisting: true);
        Assert.Throws<CorruptedArchiveException>(() => service.OpenArchive(archive));
        await Assert.ThrowsAsync<CorruptedArchiveException>(() => service.ExtractToDirectoryAsync(archive, _root));
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Equal(2, Directory.GetFiles(_root).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndependentSingleStream_AllReadEntrypointsRestoreExactBytes(bool xz)
    {
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, xz ? "payload.txt.xz" : "payload.txt.bz2");
        File.WriteAllBytes(archive, Convert.FromBase64String(xz ? Xz : Bz));
        var service = new ArchiveService();
        var entry = Assert.Single(service.OpenArchive(archive));
        Assert.Equal("payload.txt", entry.FileName);
        Assert.Equal(Payload.Length, entry.Size);
        var check = await new ArchiveCheckService().CheckAsync(archive);
        Assert.Equal(1, check.Files);
        Assert.Equal(Payload.Length, check.Bytes);
        Assert.False(check.ChecksumsVerified);
        Assert.Equal(Payload, (await SafeArchivePreview.ReadAsync(archive, entry.FileName)).Data);
        var destination = Path.Combine(_root, "all");
        await service.ExtractToDirectoryAsync(archive, destination);
        Verify(Path.Combine(destination, entry.FileName));
        var preview = Path.Combine(_root, "preview", "view.txt");
        await service.ExtractEntryAsync(archive, entry.FileName, preview);
        Verify(preview);
        var selected = Path.Combine(_root, "selected");
        await service.ExtractEntriesAsync(archive, selected, [entry.FileName]);
        Verify(Path.Combine(selected, entry.FileName));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandaloneStream_StrictPolicyPreservesExistingFilesAndReportsStaleKeys(bool xz)
    {
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, xz ? "payload.txt.xz" : "payload.txt.bz2");
        File.WriteAllBytes(archive, Convert.FromBase64String(xz ? Xz : Bz));
        var target = Path.Combine(_root, "payload.txt");
        File.WriteAllText(target, "keep");
        var service = new ArchiveService(overwriteExisting: false, requireAllSelected: true);
        await Assert.ThrowsAsync<ArchiveEntryNotFoundException>(() =>
            service.ExtractEntriesAsync(archive, _root, ["payload.txt", "stale.txt"]));
        await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() =>
            service.ExtractEntryAsync(archive, "payload.txt", target));
        await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() =>
            service.ExtractEntriesAsync(archive, _root, ["payload.txt"]));
        await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() =>
            service.ExtractToDirectoryAsync(archive, _root));
        Assert.Equal("keep", File.ReadAllText(target));
        Assert.Equal(2, Directory.GetFiles(_root).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleStream_PreReadHonorsLocalLimitAndCancellation(bool xz)
    {
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, xz ? "payload.txt.xz" : "payload.txt.bz2");
        File.WriteAllBytes(archive, Convert.FromBase64String(xz ? Xz : Bz));
        var service = new ArchiveService(overwriteExisting: false);
        using (ArchiveReadLimits.Begin(Payload.Length - 1))
        {
            Assert.Throws<ArchiveExpansionLimitException>(() => service.OpenArchive(archive));
            await Assert.ThrowsAsync<ArchiveExpansionLimitException>(() => service.ExtractToDirectoryAsync(archive, _root));
            Assert.Single(Directory.GetFiles(_root));
        }
        using (ArchiveReadLimits.Begin(long.MaxValue, new CancellationToken(true)))
            Assert.Throws<OperationCanceledException>(() => service.OpenArchive(archive));
        Assert.Equal(Payload.Length, Assert.Single(service.OpenArchive(archive)).Size);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TruncatedStream_IsRejectedAndDoesNotLeavePartialOrReplaceExistingFile(bool xz)
    {
        Directory.CreateDirectory(_root);
        var archive = Path.Combine(_root, xz ? "payload.txt.xz" : "payload.txt.bz2");
        var data = Convert.FromBase64String(xz ? Xz : Bz);
        File.WriteAllBytes(archive, data[..(data.Length / 2)]);
        var destination = Path.Combine(_root, "out");
        Directory.CreateDirectory(destination);
        var target = Path.Combine(destination, "payload.txt");
        var original = Encoding.UTF8.GetBytes("Keep this existing file.");
        File.WriteAllBytes(target, original);
        var failure = await Record.ExceptionAsync(() => new ArchiveService().ExtractToDirectoryAsync(archive, destination));
        Assert.IsAssignableFrom<ArchiveServiceException>(failure);
        Assert.Equal(SHA256.HashData(original), SHA256.HashData(File.ReadAllBytes(target)));
        Assert.Single(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
    }

    private static void Verify(string file)
        => Assert.Equal(SHA256.HashData(Payload), SHA256.HashData(File.ReadAllBytes(file)));

    public void Dispose()
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(_root).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unsafe test cleanup.");
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
