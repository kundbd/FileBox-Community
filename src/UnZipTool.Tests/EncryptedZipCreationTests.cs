using System.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class EncryptedZipCreationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-aes-create-" + Guid.NewGuid().ToString("N"));
    public EncryptedZipCreationTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AesZipRoundTripsAllFilesIncludingEmptyAndUnicode(bool split)
    {
        var input = Path.Combine(_root, "来源"); Directory.CreateDirectory(Path.Combine(input, "子目录"));
        var bytes = new byte[70000]; new Random(42).NextBytes(bytes);
        File.WriteAllBytes(Path.Combine(input, "子目录", "内容.bin"), bytes);
        File.WriteAllText(Path.Combine(input, "空.txt"), "");
        var zip = Path.Combine(_root, "out", "encrypted.zip");
        const string password = "不保存的密码-abc123!";
        var result = await new ArchiveCreateService().CreateAsync(new([input], zip,
            VolumeSizeBytes: split ? 16384 : 0, Password: password));
        var readPath = split ? result.VolumePaths![0] : zip;
        var reader = new ArchiveService();
        Assert.Equal(2, reader.OpenArchive(readPath, password).Count);
        await Assert.ThrowsAnyAsync<Exception>(() => reader.ExtractToDirectoryAsync(readPath, Path.Combine(_root, "wrong"), password: "wrong"));
        var output = Path.Combine(_root, "read");
        await reader.ExtractToDirectoryAsync(readPath, output, password: password);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(output, "来源", "子目录", "内容.bin")));
        Assert.Equal(0, new FileInfo(Path.Combine(output, "来源", "空.txt")).Length);
        Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        Assert.DoesNotContain(password, new ArchiveCreateOptions([input], zip, Password: password).ToString());
        if (!split)
        {
            using var metadata = new ICSharpCode.SharpZipLib.Zip.ZipFile(zip);
            foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in metadata)
            {
                Assert.True(entry.IsCrypted); Assert.Equal(256, entry.AESKeySize);
            }
        }
    }
    [Theory]
    [InlineData(ArchiveWriteFormat.Tar)]
    [InlineData(ArchiveWriteFormat.TarGz)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    [InlineData(ArchiveWriteFormat.Gz)]
    public async Task PasswordOnNonZipIsRejectedBeforeWriting(ArchiveWriteFormat format)
    {
        var file = Path.Combine(_root, "source.txt"); File.WriteAllText(file, "test");
        var dest = Path.Combine(_root, "out.bin");
        await Assert.ThrowsAsync<ArgumentException>(() => new ArchiveCreateService().CreateAsync(new([file], dest, format, Password: "secret")));
        Assert.False(File.Exists(dest));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationInsideLargeFileDoesNotPublishPartialOutput(bool split)
    {
        var file = Path.Combine(_root, "large.bin"); File.WriteAllBytes(file, new byte[500000]);
        var dest = Path.Combine(_root, "out.zip");
        if (!split) File.WriteAllText(dest, "previous-output");
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ArchiveCreateService().CreateAsync(
            new([file], dest, VolumeSizeBytes: split ? 16384 : 0, Password: "secret"),
            new CancelProgress(cancel), cancel.Token));
        Assert.Empty(Directory.GetFiles(_root, "*.part"));
        if (split) Assert.Empty(Directory.GetFiles(_root, "out.zip.*"));
        else Assert.Equal("previous-output", File.ReadAllText(dest));
    }
    private sealed class CancelProgress(CancellationTokenSource cancel) : IProgress<double>
    {
        public void Report(double value) => cancel.Cancel();
    }
}
