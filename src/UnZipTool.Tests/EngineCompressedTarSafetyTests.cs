using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ICSharpCode.SharpZipLib.BZip2;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;
using UnZipTool.Core.Models;

namespace UnZipTool.Tests;

public sealed class EngineCompressedTarSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-tar-safety-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(ArchiveWriteFormat.TarGz)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    public async Task NestedCompressedTar_WithEmptyEntry_PreservesEveryFile(ArchiveWriteFormat format)
    {
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        Directory.CreateDirectory(Path.Combine(source, "binary"));
        File.WriteAllBytes(Path.Combine(source, "empty", "zero.txt"), []);
        var bytes = new byte[256 * 1024];
        new Random(20261011).NextBytes(bytes);
        File.WriteAllBytes(Path.Combine(source, "binary", "data.bin"), bytes);
        File.WriteAllText(Path.Combine(source, "root.txt"), "root");
        File.WriteAllBytes(Path.Combine(source, "binary", "one.bin"), [42]);
        var archive = Path.Combine(_root, "nested" + ArchiveWriteFormats.Extension(format));
        await new ArchiveCreateService().CreateAsync(new ArchiveCreateOptions([source], archive,
            Format: format, IncludeRootFolder: false));
        var output = Path.Combine(_root, "out");
        await new ArchiveService().ExtractToDirectoryAsync(archive, output);
        Assert.Equal(4, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        Assert.Empty(File.ReadAllBytes(Path.Combine(output, "empty", "zero.txt")));
        Assert.Equal(SHA256.HashData(bytes), SHA256.HashData(File.ReadAllBytes(Path.Combine(output, "binary", "data.bin"))));
    }

    [Fact]
    public async Task RenamedBzipTar_RetainsListingWholeAndSelectedExtraction()
    {
        Directory.CreateDirectory(_root);
        var payload = new byte[2 * 1024 * 1024];
        new Random(20261011).NextBytes(payload);
        var archivePath = Path.Combine(_root, "renamed.bz2");
        using (var output = File.Create(archivePath))
        using (var compressor = new BZip2OutputStream(output, 9) { IsStreamOwner = false })
        using (var writer = new TarWriter(compressor, TarEntryFormat.Pax, leaveOpen: true))
        using (var input = new MemoryStream(payload, writable: false))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "payload.bin") { DataStream = input });
        var engine = new ArchiveService();
        Assert.Equal("payload.bin", Assert.Single(engine.OpenArchive(archivePath)).FileName);
        var destination = Path.Combine(_root, "all");
        await engine.ExtractToDirectoryAsync(archivePath, destination);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(File.ReadAllBytes(Path.Combine(destination, "payload.bin"))));
        var selected = Path.Combine(_root, "selected");
        await engine.ExtractEntriesAsync(archivePath, selected, ["payload.bin"]);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(File.ReadAllBytes(Path.Combine(selected, "payload.bin"))));
        var preview = Path.Combine(_root, "preview.bin");
        await engine.ExtractEntryAsync(archivePath, "payload.bin", preview);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(File.ReadAllBytes(preview)));
    }

    [Theory]
    [InlineData(false, "../escape.txt", false)]
    [InlineData(true, "../escape.txt", false)]
    [InlineData(false, "folder/../../escape.txt", false)]
    [InlineData(true, "C:/escape.txt", false)]
    [InlineData(false, "link", true)]
    [InlineData(true, "link", true)]
    public async Task CompressedTar_PreflightRejectsUnsafeLaterEntryBeforeWritingBenignFile(
        bool bzip, string unsafeKey, bool symbolicLink)
    {
        Directory.CreateDirectory(_root);
        var sentinelPath = Path.Combine(_root, "outside-sentinel.txt");
        var sentinel = Encoding.UTF8.GetBytes("Do not alter this existing file.");
        File.WriteAllBytes(sentinelPath, sentinel);
        var archivePath = Path.Combine(_root, bzip ? "unsafe.tar.bz2" : "unsafe.tar.gz");
        using (var output = File.Create(archivePath))
        {
            using Stream compressor = bzip
                ? new BZip2OutputStream(output, 9) { IsStreamOwner = false }
                : new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true);
            using var writer = new TarWriter(compressor, TarEntryFormat.Pax, leaveOpen: true);
            using var goodBytes = new MemoryStream(Encoding.UTF8.GetBytes("benign"), writable: false);
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "benign.txt") { DataStream = goodBytes });
            if (symbolicLink)
                writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, unsafeKey) { LinkName = "../outside-sentinel.txt" });
            else
            {
                using var badBytes = new MemoryStream(Encoding.UTF8.GetBytes("malicious"), writable: false);
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, unsafeKey) { DataStream = badBytes });
            }
        }

        var destination = Path.Combine(_root, "out");
        await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            new ArchiveService().ExtractToDirectoryAsync(archivePath, destination));
        Assert.Equal(SHA256.HashData(sentinel), SHA256.HashData(File.ReadAllBytes(sentinelPath)));
        Assert.False(File.Exists(Path.Combine(_root, "escape.txt")));
        Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
    }

    public void Dispose()
    {
        var tempPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        var fullRoot = Path.GetFullPath(_root);
        if (!fullRoot.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid test cleanup root.");
        if (Directory.Exists(fullRoot)) Directory.Delete(fullRoot, recursive: true);
    }
}
