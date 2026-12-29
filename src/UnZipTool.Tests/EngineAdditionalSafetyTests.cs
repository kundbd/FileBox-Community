using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class EngineAdditionalSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-auth-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("whole")]
    [InlineData("selected")]
    [InlineData("preview")]
    public async Task AesZip_ModifiedAuthenticationTag_RejectsAndPreservesExistingTarget(string operation)
    {
        Directory.CreateDirectory(_root);
        var source = Path.Combine(_root, "payload.bin");
        File.WriteAllBytes(source, Encoding.UTF8.GetBytes("Authenticated archive payload."));
        var archivePath = Path.Combine(_root, "authenticated.zip");
        await new ArchiveCreateService().CreateAsync(new ArchiveCreateOptions([source], archivePath,
            Format: ArchiveWriteFormat.Zip, Password: "public-auth-test"));
        var bytes = File.ReadAllBytes(archivePath);
        var central = FindCentral(bytes);
        var compressedSize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(central + 20)));
        var dataOffset = 30 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26))
            + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        Assert.True(compressedSize >= 28);
        bytes[dataOffset + compressedSize - 1] ^= 0x80;
        File.WriteAllBytes(archivePath, bytes);
        var output = Path.Combine(_root, "out");
        Directory.CreateDirectory(output);
        var target = Path.Combine(output, "payload.bin");
        var sentinel = Encoding.UTF8.GetBytes("Keep this existing target.");
        File.WriteAllBytes(target, sentinel);
        var engine = new ArchiveService();
        await Assert.ThrowsAnyAsync<ArchiveServiceException>(() => operation switch
        {
            "selected" => engine.ExtractEntriesAsync(archivePath, output, ["payload.bin"], password: "public-auth-test"),
            "preview" => engine.ExtractEntryAsync(archivePath, "payload.bin", target, password: "public-auth-test"),
            _ => engine.ExtractToDirectoryAsync(archivePath, output, password: "public-auth-test")
        });
        Assert.Equal(SHA256.HashData(sentinel), SHA256.HashData(File.ReadAllBytes(target)));
        Assert.Single(Directory.GetFiles(output));
    }

    [Fact]
    public async Task LegacyGbkZip_PreservesChineseBasenameAndExactPayload()
    {
        Directory.CreateDirectory(_root);
        var archivePath = Path.Combine(_root, "legacy.zip");
        var payload = Encoding.UTF8.GetBytes("Legacy filename payload.");
        using (var output = File.Create(archivePath))
        using (var writer = new ZipArchive(output, ZipArchiveMode.Create))
        using (var entry = writer.CreateEntry("abcd.txt", CompressionLevel.NoCompression).Open())
            entry.Write(payload);
        var bytes = File.ReadAllBytes(archivePath);
        var central = FindCentral(bytes);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var filename = Encoding.GetEncoding(936).GetBytes("中文.txt");
        Assert.Equal(8, filename.Length);
        filename.CopyTo(bytes, 30);
        filename.CopyTo(bytes, central + 46);
        // No UTF-8 flag; exercise the existing archive encoding policy.
        bytes[7] &= 0xf7;
        bytes[central + 9] &= 0xf7;
        File.WriteAllBytes(archivePath, bytes);
        var destination = Path.Combine(_root, "legacy-output");
        await new ArchiveService().ExtractToDirectoryAsync(archivePath, destination);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(File.ReadAllBytes(Path.Combine(destination, "中文.txt"))));
    }

    private static int FindCentral(byte[] bytes)
    {
        for (var index = 30; index < bytes.Length - 4; index++)
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index)) == 0x02014b50) return index;
        throw new InvalidDataException("Missing central directory.");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
