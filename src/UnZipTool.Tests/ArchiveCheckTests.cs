using System.Buffers.Binary;
using System.IO;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;
using UnZipTool.Core.Exceptions;

namespace UnZipTool.Tests;

public sealed class ArchiveCheckTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-check-" + Guid.NewGuid().ToString("N"));
    public ArchiveCheckTests() => Directory.CreateDirectory(_root);
    private string At(string name) => Path.Combine(_root, name);
    private async Task<string> Create(string? password = null, ArchiveWriteFormat format = ArchiveWriteFormat.Zip, long volume = 0)
    {
        File.WriteAllText(At("source.txt"), volume > 0 ? string.Concat(Enumerable.Range(0, 20000).Select(_ => Guid.NewGuid().ToString())) : "checking-test");
        await new ArchiveCreateService().CreateAsync(new([At("source.txt")], At("bundle" + ArchiveWriteFormats.Extension(format)), format, Password: password, VolumeSizeBytes: volume));
        return At("bundle" + ArchiveWriteFormats.Extension(format) + (volume > 0 ? ".001" : ""));
    }
    [Theory][InlineData(null)][InlineData("password")]
    public async Task PlainAndEncryptedVerifiedWithoutExtracting(string? password)
    {
        var path = await Create(password); var before = Directory.GetFiles(_root).Order().ToArray();
        var result = await new ArchiveCheckService().CheckAsync(path, password);
        Assert.True(result.ChecksumsVerified); Assert.Equal(1, result.Files); Assert.Equal(13, result.Bytes);
        Assert.Equal(before, Directory.GetFiles(_root).Order().ToArray()); Assert.Empty(Directory.GetDirectories(_root));
    }
    [Fact] public async Task EncryptedRequiresPassword()
    {
        var path = await Create("password");
        await Assert.ThrowsAsync<ArchiveEncryptedException>(() => new ArchiveCheckService().CheckAsync(path));
        await Assert.ThrowsAnyAsync<Exception>(() => new ArchiveCheckService().CheckAsync(path, "wrong"));
    }
    [Fact] public async Task CorruptedCrcIsRejected()
    {
        var path = await Create(); var bytes = File.ReadAllBytes(path);
        var offset = -1;
        for (var i = 0; i < bytes.Length - 20; i++) if (bytes.AsSpan(i, 4).SequenceEqual(new byte[] { 80, 75, 1, 2 })) { offset = i; break; }
        Assert.True(offset > 0); bytes[offset + 16] ^= 1; File.WriteAllBytes(path, bytes);
        await Assert.ThrowsAnyAsync<Exception>(() => new ArchiveCheckService().CheckAsync(path));
    }
    [Fact] public async Task AesAuthenticationDamageIsRejected()
    {
        var path = await Create("password"); var bytes = File.ReadAllBytes(path);
        var start = 30 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26)) + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(path))
        {
            var entry = (ICSharpCode.SharpZipLib.Zip.ZipEntry)zip[0];
            bytes[start + checked((int)entry.CompressedSize) - 1] ^= 1;
        }
        File.WriteAllBytes(path, bytes);
        await Assert.ThrowsAnyAsync<Exception>(() => new ArchiveCheckService().CheckAsync(path, "password"));
    }
    [Fact] public async Task OtherFormatDoesNotClaimCrcVerification()
    {
        var path = await Create(format: ArchiveWriteFormat.Tar);
        var result = await new ArchiveCheckService().CheckAsync(path);
        Assert.False(result.ChecksumsVerified); Assert.Equal(1, result.Files); Assert.Contains("未进行", result.Describe());
    }
    [Fact] public async Task SplitZipCanBeCheckedFromAnyPart()
    {
        var first = await Create(volume: 65536); var volumes = ArchiveInput.DescribeVolumes(first);
        Assert.True(volumes.Count > 1);
        Assert.True((await new ArchiveCheckService().CheckAsync(volumes[^1])).ChecksumsVerified);
    }
    [Fact] public async Task MissingTwoConsecutivePartsIsRejected()
    {
        var first = await Create(volume: 65536); var volumes = ArchiveInput.DescribeVolumes(first);
        Assert.True(volumes.Count > 4); File.Delete(volumes[1]); File.Delete(volumes[2]);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => new ArchiveCheckService().CheckAsync(first));
        Assert.Contains("002", error.Message);
    }
    [Fact] public async Task MissingLastPartIsNotReportedAsSuccessful()
    {
        var first = await Create(volume: 65536); var volumes = ArchiveInput.DescribeVolumes(first); File.Delete(volumes[^1]);
        await Assert.ThrowsAnyAsync<Exception>(() => new ArchiveCheckService().CheckAsync(first));
    }
    [Fact] public async Task CancelledCheckDoesNotSucceed()
    {
        var path = await Create(); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ArchiveCheckService().CheckAsync(path, token: cts.Token));
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
