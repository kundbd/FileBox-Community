using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Formats;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class ArchiveResourceSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filebox-read-").FullName;
    private string At(string file) => Path.Combine(_root, file);

    [Fact]
    public void Rar4AndRar5AreRecognizedWithoutAFileExtension()
    {
        using var older = new MemoryStream("Rar!\x1a\x07\x00"u8.ToArray());
        using var newer = new MemoryStream("Rar!\x1a\x07\x01\x00"u8.ToArray());
        Assert.Equal(ArchiveFormat.Rar, ArchiveFormatDetector.DetectByMagicNumber(older));
        Assert.Equal(ArchiveFormat.Rar, ArchiveFormatDetector.DetectByMagicNumber(newer));
    }

    [Fact]
    public void NativeRarPartsAreGroupedByStemAndOrderedNumerically()
    {
        var parts = Enumerable.Range(1, 12).Select(i => At($"项目.part{i}.rar")).ToArray();
        foreach (string part in parts.Reverse()) File.WriteAllBytes(part, []);
        File.WriteAllBytes(At("项目1.part1.rar"), []);
        Assert.True(ArchiveInput.IsVolumePart(parts[11]));
        Assert.Equal("项目", ArchiveInput.GetArchiveBaseName(parts[11]));
        Assert.Equal(parts[0], ArchiveInput.GetFirstVolumePath(parts[11]));
        Assert.Equal(parts, ArchiveInput.DescribeVolumes(parts[11]));
        File.Delete(parts[7]);
        var error = Assert.Throws<ArchiveServiceException>(() => ArchiveInput.DescribeVolumes(parts[11]));
        Assert.Contains("8", error.Message);
        File.Delete(parts[0]);
        Assert.Throws<ArchiveServiceException>(() => ArchiveInput.DescribeVolumes(parts[11]));
    }

    [Theory]
    [InlineData("COM¹.txt")]
    [InlineData("COM².ext")]
    [InlineData("dir/LPT³.txt")]
    [InlineData("dir/NUL .txt")]
    [InlineData("dir/name/")]
    public async Task InvalidRenameLeavesTheSourceUntouched(string name)
    {
        var zip = At("source.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var output = archive.CreateEntry("valid.txt").Open()) output.Write("test"u8);
        var original = File.ReadAllBytes(zip);
        await Assert.ThrowsAnyAsync<IOException>(() => new ZipEditService().EditAsync(zip,
            new(Rename: new Dictionary<string, string> { ["valid.txt"] = name })));
        Assert.Equal(original, File.ReadAllBytes(zip));
        Assert.Single(Directory.EnumerateFiles(_root));
    }

    [Fact]
    public async Task CheckPreviewAndRecoveryEnforceTheExpansionBudget()
    {
        var zip = At("oversized.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var output = archive.CreateEntry("note.txt", CompressionLevel.NoCompression).Open())
            output.Write("test"u8);
        var bytes = File.ReadAllBytes(zip);
        var directory = bytes.AsSpan().IndexOf("PK\x01\x02"u8);
        Assert.True(directory > 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(22), 300 * 1024 * 1024);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(directory + 24), 300 * 1024 * 1024);
        File.WriteAllBytes(zip, bytes);
        var check = await Assert.ThrowsAnyAsync<IOException>(() => new ArchiveCheckService().CheckAsync(zip));
        Assert.Contains("压缩比", check.Message);
        var preview = await Assert.ThrowsAnyAsync<IOException>(() => SafeArchivePreview.ReadAsync(zip, "note.txt"));
        Assert.Contains("压缩比", preview.Message);
        var recovered = await new ZipRecoveryService().RecoverAsync(zip, At("recovered"));
        Assert.Equal(0, recovered.Files);
        Assert.Contains("压缩比", Assert.Single(recovered.Issues).Reason);
        Assert.False(File.Exists(At("recovered/note.txt")));
    }

    [Theory]
    [InlineData(ArchiveWriteFormat.Tar)]
    [InlineData(ArchiveWriteFormat.TarGz)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    [InlineData(ArchiveWriteFormat.SevenZip)]
    [InlineData(ArchiveWriteFormat.Zip)]
    public async Task CheckAndPreviewUseInnerEntries(ArchiveWriteFormat format)
    {
        var source = At("input");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(At("input/one.txt"), "abc"u8.ToArray());
        File.WriteAllBytes(At("input/乙.txt"), "xyz"u8.ToArray());
        var archive = At("pack" + ArchiveWriteFormats.Extension(format));
        await new ArchiveCreateService().CreateAsync(new([source], archive, format));
        var result = await new ArchiveCheckService().CheckAsync(archive);
        Assert.Equal(2, result.Files);
        Assert.Equal(6, result.Bytes);
        Assert.Equal(format == ArchiveWriteFormat.Zip, result.ChecksumsVerified);
        var name = new ArchiveService().OpenArchive(archive).Single(e => e.FileName.EndsWith("乙.txt", StringComparison.Ordinal)).FileName;
        var preview = await SafeArchivePreview.ReadAsync(archive, name);
        Assert.False(preview.IsImage);
        Assert.Equal("xyz", Encoding.UTF8.GetString(preview.Data));
    }

    [Fact]
    public async Task RecognizedZipAliasUsesTheSameVerificationAsZip()
    {
        var file = At("source.cbz");
        using (var archive = ZipFile.Open(file, ZipArchiveMode.Create))
        using (var output = archive.CreateEntry("valid.txt").Open()) output.Write("test"u8);
        var result = await new ArchiveCheckService().CheckAsync(file);
        Assert.True(result.ChecksumsVerified);
        Assert.Equal(1, result.Files);
        Assert.Equal(4, result.Bytes);
    }

    public void Dispose() => Directory.Delete(_root, true);
}
