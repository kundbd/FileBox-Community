using System.IO;
using UnZipTool.App;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class ArchiveCommandsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-cli-tests-" + Guid.NewGuid().ToString("N"));
    public ArchiveCommandsTests() => Directory.CreateDirectory(_root);
    private string At(string name) => Path.Combine(_root,name);
    [Fact] public async Task CreateCheckExtractAndRecoverAreNoninteractive()
    {
        File.WriteAllText(At("source.txt"), "content");
        Assert.Equal(0, await ArchiveCommands.RunAsync(["create",At("archive.zip"),At("source.txt"),"--json"]));
        Assert.Equal(0, await ArchiveCommands.RunAsync(["check",At("archive.zip"),"--json"]));
        Assert.Equal(0, await ArchiveCommands.RunAsync(["extract",At("archive.zip"),At("output"),"--json"]));
        Assert.Equal("content",File.ReadAllText(At("output/source.txt")));
        Assert.Equal(0, await ArchiveCommands.RunAsync(["recover",At("archive.zip"),At("recovery"),"--json"]));
        Assert.True(File.Exists(At("recovery/recovery-report.json")));
    }
    [Theory][InlineData("unknown")][InlineData("check")][InlineData("create")][InlineData("extract")][InlineData("recover")]
    public async Task BadArgumentsExitTwo(string verb) => Assert.Equal(2,await ArchiveCommands.RunAsync([verb,"--json"]));
    [Fact]
    public async Task RejectsDuplicateOrMisplacedOptionsBeforeAccessingFiles()
    {
        Assert.Equal(2, await ArchiveCommands.RunAsync(["check", At("unused.zip"), "--format", "zip"]));
        Assert.Equal(2, await ArchiveCommands.RunAsync(["recover", At("unused.zip"), At("result"), "--protect-names"]));
        Assert.Equal(2, await ArchiveCommands.RunAsync(["create", At("unused.zip"), At("missing"), "--format", "tar", "--format", "zip"]));
        Assert.Equal(2, await ArchiveCommands.RunAsync(["check", At("unused.zip"), "--password-env", "--json"]));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }
    [Theory]
    [InlineData("input.zip", "504B0304")]
    [InlineData("input.7Z", "377ABCAF271C")]
    [InlineData("input.tar.gz", "1F8B")]
    [InlineData("input.tar.bz2", "425A68")]
    [InlineData("input.gz", "1F8B")]
    public async Task CreateInfersFormatFromTheWholeFileName(string output, string magic)
    {
        File.WriteAllText(At("source.txt"), "file content");
        Assert.Equal(0, await ArchiveCommands.RunAsync(["create", At(output), At("source.txt"), "--json"]));
        var data = await File.ReadAllBytesAsync(At(output));
        Assert.StartsWith(magic, Convert.ToHexString(data), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectConflictingFormatOrUnknownExtensionWithoutWriting()
    {
        File.WriteAllText(At("source.txt"), "data");
        Assert.Equal(2, await ArchiveCommands.RunAsync(["create", At("item.7z"), At("source.txt"), "--format", "zip"]));
        Assert.Equal(2, await ArchiveCommands.RunAsync(["create", At("item.rar"), At("source.txt")]));
        Assert.Single(Directory.GetFiles(_root));
        Assert.Equal(0, await ArchiveCommands.RunAsync(["--help"]));
    }

    [Fact] public async Task ExistingOutputAndFailedPasswordDoNotModifyFiles()
    {
        File.WriteAllText(At("source.txt"), "content"); File.WriteAllText(At("keep.zip"),"original");
        Assert.Equal(3,await ArchiveCommands.RunAsync(["create",At("keep.zip"),At("source.txt"),"--json"]));
        Assert.Equal("original",File.ReadAllText(At("keep.zip")));
        await new ArchiveCreateService().CreateAsync(new([At("source.txt")],At("encrypted.zip"), Password: "secret"));
        Assert.Equal(3,await ArchiveCommands.RunAsync(["extract",At("encrypted.zip"),At("failed"),"--json"]));
        Assert.False(Directory.Exists(At("failed")));
    }
    [Fact] public async Task PasswordEnvironmentSupportsPrivateZipWithoutCommandLinePassword()
    {
        var variable = "FILEBOX_TEST_PASSWORD_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable,"secret");
        try
        {
            File.WriteAllText(At("private.txt"),"private-content");
            Assert.Equal(0,await ArchiveCommands.RunAsync(["create",At("private.zip"),At("private.txt"),"--protect-names","--password-env",variable,"--json"]));
            Assert.Equal(0,await ArchiveCommands.RunAsync(["extract",At("private.zip"),At("private-out"),"--password-env",variable,"--json"]));
            Assert.Equal("private-content",File.ReadAllText(At("private-out/private.txt")));
        }
        finally { Environment.SetEnvironmentVariable(variable,null); }
    }
    [Fact] public async Task MissingPasswordVariableExitsTwo()
    {
        Assert.Equal(2,await ArchiveCommands.RunAsync(["check",At("a.zip"),"--password-env","FILEBOX_MISSING_"+Guid.NewGuid().ToString("N"),"--json"]));
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root,true); }
}
