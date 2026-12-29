using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class SelfExtractingArchiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-sfx-tests-" + Guid.NewGuid().ToString("N"));
    public SelfExtractingArchiveTests() => Directory.CreateDirectory(_root);
    private string At(string name) => Path.Combine(_root, name);
    private async Task<string> Create(string? password = null)
    {
        File.WriteAllText(At("中文.txt"), "文件盒子测试");
        using var stub = new MemoryStream(new byte[] { 77, 90, 0, 0 });
        await SelfExtractingArchive.CreateAsync(new ArchiveCreateOptions([At("中文.txt")], At("bundle.exe"), Password: password), stub);
        return At("bundle.exe");
    }
    [Theory][InlineData(null)][InlineData("test-password")]
    public async Task PlainAndEncryptedRoundTrip(string? password)
    {
        var exe = await Create(password);
        await SelfExtractingArchive.ExtractAsync(exe, At("result"), password);
        Assert.Equal("文件盒子测试", File.ReadAllText(At("result/中文.txt")));
        Assert.Empty(Directory.GetDirectories(_root, ".filebox-extract-*"));
    }
    [Fact] public async Task WrongPasswordLeavesNoResult()
    {
        var exe = await Create("correct");
        await Assert.ThrowsAnyAsync<Exception>(() => SelfExtractingArchive.ExtractAsync(exe, At("result"), "wrong"));
        Assert.False(Directory.Exists(At("result")));
        Assert.Empty(Directory.GetDirectories(_root, ".filebox-extract-*"));
    }
    [Fact] public async Task ExistingContentIsPreserved()
    {
        var exe = await Create(); Directory.CreateDirectory(At("result")); File.WriteAllText(At("result/old.txt"), "old");
        await Assert.ThrowsAsync<IOException>(() => SelfExtractingArchive.ExtractAsync(exe, At("result")));
        Assert.Equal("old", File.ReadAllText(At("result/old.txt")));
    }
    [Fact] public async Task EmptyExistingDirectoryIsAccepted()
    {
        var exe = await Create(); Directory.CreateDirectory(At("result"));
        await SelfExtractingArchive.ExtractAsync(exe, At("result"));
        Assert.True(File.Exists(At("result/中文.txt")));
    }
    [Fact] public async Task DamagedPayloadRejectedBeforeWritingFiles()
    {
        var exe = await Create(); var bytes = File.ReadAllBytes(exe); bytes[12] ^= 128; File.WriteAllBytes(exe, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => SelfExtractingArchive.ExtractAsync(exe, At("result")));
        Assert.False(Directory.Exists(At("result")));
    }
    [Theory][InlineData(long.MaxValue)][InlineData(-1)][InlineData(0)]
    public async Task InvalidOffsetRejected(long offset)
    {
        var exe = await Create(); var bytes = File.ReadAllBytes(exe);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(bytes.Length - 48), offset); File.WriteAllBytes(exe, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => SelfExtractingArchive.ExtractAsync(exe, At("result")));
    }
    [Fact] public async Task CancelledCreationPreservesOldExecutable()
    {
        File.WriteAllText(At("old.exe"), "old"); File.WriteAllText(At("source.txt"), "source");
        using var stub = new MemoryStream(new byte[] { 77, 90 }); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SelfExtractingArchive.CreateAsync(new([At("source.txt")], At("old.exe")), stub, token: cts.Token));
        Assert.Equal("old", File.ReadAllText(At("old.exe"))); Assert.Empty(Directory.GetFiles(_root, ".filebox-sfx-*"));
    }
    [Fact] public async Task CancelledExtractionPreservesEmptyTarget()
    {
        var exe = await Create(); Directory.CreateDirectory(At("result")); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SelfExtractingArchive.ExtractAsync(exe, At("result"), token: cts.Token));
        Assert.Empty(Directory.GetFileSystemEntries(At("result")));
    }
    [Fact] public async Task TraversalPayloadIsRejectedAndStageRemoved()
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(archive.CreateEntry("../outside.txt").Open())) writer.Write("unsafe");
        var payload = zip.ToArray(); var footer = new byte[64]; "FBXSFX01"u8.CopyTo(footer);
        BinaryPrimitives.WriteInt32LittleEndian(footer.AsSpan(8), 1);
        BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(16), 2);
        BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(24), payload.Length);
        SHA256.HashData(payload).CopyTo(footer, 32);
        File.WriteAllBytes(At("unsafe.exe"), new byte[] { 77, 90 }.Concat(payload).Concat(footer).ToArray());
        await Assert.ThrowsAnyAsync<Exception>(() => SelfExtractingArchive.ExtractAsync(At("unsafe.exe"), At("result")));
        Assert.False(File.Exists(At("outside.txt"))); Assert.False(Directory.Exists(At("result")));
        Assert.Empty(Directory.GetDirectories(_root, ".filebox-extract-*"));
    }
    [Fact] public async Task CancellingAfterExtractionStartsRemovesOnlyStaging()
    {
        var exe = await Create(); using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SelfExtractingArchive.ExtractAsync(exe, At("result"),
            progress: new CallbackProgress(p => { if (p > 20) cts.Cancel(); }), token: cts.Token));
        Assert.False(Directory.Exists(At("result")));
        Assert.Empty(Directory.GetDirectories(_root, ".filebox-extract-*"));
        Assert.Equal("文件盒子测试", File.ReadAllText(At("中文.txt")));
    }
    [Fact] public async Task SplitOutputIsRefused()
    {
        using var stub = new MemoryStream(new byte[] { 77, 90 });
        await Assert.ThrowsAsync<ArgumentException>(() => SelfExtractingArchive.CreateAsync(new([], At("bundle.exe"), VolumeSizeBytes: 100), stub));
    }
    [Fact] public async Task SourceCannotBeOverwrittenByOutput()
    {
        File.WriteAllText(At("source.exe"), "source"); using var stub = new MemoryStream(new byte[] { 77, 90 });
        await Assert.ThrowsAsync<ArgumentException>(() => SelfExtractingArchive.CreateAsync(new([At("source.exe")], At("source.exe")), stub));
        Assert.Equal("source", File.ReadAllText(At("source.exe")));
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    private sealed class CallbackProgress(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }
}
