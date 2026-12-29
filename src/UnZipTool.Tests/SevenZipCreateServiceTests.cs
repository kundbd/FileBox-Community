using System.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class SevenZipCreateServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-7z-service-" + Guid.NewGuid().ToString("N"));
    public SevenZipCreateServiceTests() => Directory.CreateDirectory(_root);
    private string At(string name) => Path.Combine(_root, name);
    [Theory][InlineData(true)][InlineData(false)]
    public async Task MainCreateServiceHandlesDirectoriesAndStatistics(bool root)
    {
        Directory.CreateDirectory(At("source/empty")); File.WriteAllText(At("source/data.txt"), "abc");
        var result = await new ArchiveCreateService().CreateAsync(new([At("source")], At("result.7z"), ArchiveWriteFormat.SevenZip, IncludeRootFolder: root));
        Assert.Equal(1, result.EntryCount); Assert.Equal(3, result.SourceBytes); Assert.True(result.ArchiveBytes > 0);
        await new ArchiveService().ExtractToDirectoryAsync(result.DestinationPath, At("out"));
        var prefix = root ? "out/source" : "out";
        Assert.Equal("abc", File.ReadAllText(At(prefix + "/data.txt"))); Assert.True(Directory.Exists(At(prefix + "/empty")));
    }
    [Theory][InlineData("password")][InlineData("level")][InlineData("volume")][InlineData("extension")]
    public async Task UnsupportedOptionsAreRejected(string kind)
    {
        File.WriteAllText(At("source.txt"), "data");
        var options = new ArchiveCreateOptions([At("source.txt")], At(kind == "extension" ? "result.zip" : "result.7z"), ArchiveWriteFormat.SevenZip,
            Level: kind == "level" ? ArchiveCompressionLevel.Maximum : ArchiveCompressionLevel.Normal,
            Password: kind == "password" ? "secret" : null, VolumeSizeBytes: kind == "volume" ? 100 : 0);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => new ArchiveCreateService().CreateAsync(options));
        Assert.False(File.Exists(options.DestinationPath));
    }
    [Fact]
    public async Task SourceContainedOutputAndExistingOutputArePreserved()
    {
        Directory.CreateDirectory(At("source")); File.WriteAllText(At("source/data.txt"), "original");
        await Assert.ThrowsAnyAsync<ArgumentException>(() => new ArchiveCreateService().CreateAsync(new([At("source")], At("source/out.7z"), ArchiveWriteFormat.SevenZip)));
        File.WriteAllText(At("keep.7z"), "keep");
        await Assert.ThrowsAnyAsync<IOException>(() => new ArchiveCreateService().CreateAsync(new([At("source")], At("keep.7z"), ArchiveWriteFormat.SevenZip)));
        Assert.Equal("keep", File.ReadAllText(At("keep.7z"))); Assert.Equal("original", File.ReadAllText(At("source/data.txt")));
    }
    public void Dispose() => Directory.Delete(_root, true);
}
