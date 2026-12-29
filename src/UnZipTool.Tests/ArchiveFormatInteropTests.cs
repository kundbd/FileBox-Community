using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class ArchiveFormatInteropTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filebox-format-").FullName;
    private string At(string name) => Path.Combine(_root, name);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task CreatedZipMarksUnicodeFileAndDirectoryNamesInBothHeaders()
    {
        Directory.CreateDirectory(At("资料/空目录"));
        File.WriteAllText(At("资料/樣本 🧰.txt"), "本地文件");
        var archive = At("created.zip");
        await new ArchiveCreateService().CreateAsync(new([At("资料")], archive,
            ArchiveWriteFormat.Zip, IncludeRootFolder: true));

        // An independent reader must not need to guess the encoding of an unmarked name.
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Read, Encoding.Latin1);
        Assert.Equal(2, zip.Entries.Count);
        Assert.NotNull(zip.GetEntry("资料/空目录/"));
        var file = Assert.IsType<ZipArchiveEntry>(zip.GetEntry("资料/樣本 🧰.txt"));
        using var reader = new StreamReader(file.Open());
        Assert.Equal("本地文件", await reader.ReadToEndAsync());

        var bytes = await File.ReadAllBytesAsync(archive);
        int U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));
        uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
        var end = bytes.Length - 22; // Newly created archive, no ZIP comment.
        Assert.Equal(0x06054b50u, U32(end));
        var central = checked((int)U32(end + 16));
        foreach (var entry in zip.Entries)
        {
            Assert.Equal(0x02014b50u, U32(central));
            Assert.True((U16(central + 8) & 0x0800) != 0, entry.FullName);
            var local = checked((int)U32(central + 42));
            Assert.Equal(0x04034b50u, U32(local));
            Assert.True((U16(local + 6) & 0x0800) != 0, entry.FullName);
            // A mismatched directory method is a "Headers Error" in 7-Zip.
            Assert.Equal(U16(central + 10), U16(local + 8));
            Assert.Equal(entry.Name.Length == 0 ? 0 : 8, U16(local + 8));
            central += 46 + U16(central + 28) + U16(central + 30) + U16(central + 32);
        }
        Assert.Equal(end, central);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptySevenZipMembersDoNotRequestAPassword(bool includeData)
    {
        Directory.CreateDirectory(At("source/空目录"));
        File.WriteAllBytes(At("source/空.txt"), []);
        File.WriteAllBytes(At("source/empty.txt"), []);
        if (includeData) File.WriteAllBytes(At("source/message.txt"), [65, 66, 67]);
        var archive = At("created.7z");
        await new ArchiveCreateService().CreateAsync(new([At("source")], archive,
            ArchiveWriteFormat.SevenZip, IncludeRootFolder: false));
        var service = new ArchiveService(overwriteExisting: false, requireAllSelected: true);
        var entries = service.OpenArchive(archive);
        Assert.Equal(includeData ? 3 : 2, entries.Count);
        Assert.All(entries, entry => Assert.False(entry.IsEncrypted, entry.FileName));
        var check = await new ArchiveCheckService().CheckAsync(archive);
        Assert.Equal(entries.Count, check.Files);
        Assert.Equal(includeData ? 3 : 0, check.Bytes);
        Assert.Empty((await SafeArchivePreview.ReadAsync(archive, "空.txt")).Data);
        await service.ExtractToDirectoryAsync(archive, At("all"));
        Assert.True(Directory.Exists(At("all/空目录")));
        Assert.Empty(File.ReadAllBytes(At("all/空.txt")));
        Assert.Empty(File.ReadAllBytes(At("all/empty.txt")));
        if (includeData) Assert.Equal("ABC", File.ReadAllText(At("all/message.txt")));
        await service.ExtractEntriesAsync(archive, At("selected"), ["空.txt"]);
        Assert.Empty(File.ReadAllBytes(At("selected/空.txt")));
        Assert.Single(Directory.GetFiles(At("selected")));
    }

    [Fact]
    public async Task EmptyAesZipMemberStillRequiresItsPassword()
    {
        File.WriteAllBytes(At("empty.txt"), []);
        var archive = At("protected.zip");
        await new ArchiveCreateService().CreateAsync(new([At("empty.txt")], archive,
            ArchiveWriteFormat.Zip, Password: "test-only"));
        var service = new ArchiveService();
        Assert.True(Assert.Single(service.OpenArchive(archive)).IsEncrypted);
        await Assert.ThrowsAsync<ArchiveEncryptedException>(() => new ArchiveCheckService().CheckAsync(archive));
        await Assert.ThrowsAsync<ArchiveEncryptedException>(() => SafeArchivePreview.ReadAsync(archive, "empty.txt"));
        await Assert.ThrowsAsync<ArchiveEncryptedException>(() => service.ExtractToDirectoryAsync(archive, At("blocked")));
        Assert.False(File.Exists(At("blocked/empty.txt")));
        await service.ExtractToDirectoryAsync(archive, At("allowed"), password: "test-only");
        Assert.Empty(File.ReadAllBytes(At("allowed/empty.txt")));
    }
}

