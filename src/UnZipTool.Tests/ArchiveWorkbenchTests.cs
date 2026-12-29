using System.IO;
using System.Text;
using ICSharpCode.SharpZipLib.Zip;
using UnZipTool.Core.Services;
using UnZipTool.Core.Models;
using UnZipTool.Core.Exceptions;

namespace UnZipTool.Tests;

public sealed class ArchiveWorkbenchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-workbench-" + Guid.NewGuid().ToString("N"));
    public ArchiveWorkbenchTests() => Directory.CreateDirectory(_root);
    private string At(string name) => Path.Combine(_root, name);
    private async Task<string> Zip(string? password = null)
    {
        File.WriteAllText(At("first.txt"), "first-content"); File.WriteAllText(At("second.txt"), "second-content");
        await new ArchiveCreateService().CreateAsync(new([At("first.txt"), At("second.txt")], At("original.zip"), Password: password));
        return At("original.zip");
    }
    [Theory][InlineData(null)][InlineData("secret")]
    public async Task EditAddDeleteRenameRoundTripPreservesEncryption(string? password)
    {
        var path = await Zip(password); File.WriteAllText(At("new.txt"), "new-content");
        await new ZipEditService().EditAsync(path, new(Delete: ["first.txt"], Rename: new Dictionary<string,string> { ["second.txt"] = "folder/renamed.txt" }, AddFiles: [At("new.txt")]), password);
        var entries = new ArchiveService().OpenArchive(path); Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.FileName == "folder/renamed.txt");
        Assert.All(entries, e => Assert.Equal(password is not null, e.IsEncrypted));
        await new ArchiveService().ExtractToDirectoryAsync(path, At("edited"), password: password);
        Assert.Equal("second-content", File.ReadAllText(At("edited/folder/renamed.txt")));
        Assert.Equal("new-content", File.ReadAllText(At("edited/new.txt")));
    }
    [Theory][InlineData("../escape.txt")][InlineData("C:/escape.txt")][InlineData("second.txt")][InlineData("CON")]
    public async Task FailedEditPreservesExactOriginal(string name)
    {
        var path = await Zip(); var original = File.ReadAllBytes(path);
        await Assert.ThrowsAnyAsync<Exception>(() => new ZipEditService().EditAsync(path, new(Rename: new Dictionary<string,string> { ["first.txt"] = name })));
        Assert.Equal(original, File.ReadAllBytes(path)); Assert.Single(Directory.GetFiles(_root, "*.zip"));
    }
    [Fact] public async Task EditCancellationPreservesOriginal()
    {
        var path = await Zip(); var original = File.ReadAllBytes(path); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ZipEditService().EditAsync(path, new(Delete: ["first.txt"]), token: cts.Token));
        Assert.Equal(original, File.ReadAllBytes(path));
    }
    [Fact] public async Task WrongEditPasswordPreservesOriginal()
    {
        var path = await Zip("correct"); var original = File.ReadAllBytes(path);
        await Assert.ThrowsAnyAsync<Exception>(() => new ZipEditService().EditAsync(path, new(Delete: ["first.txt"]), "wrong"));
        Assert.Equal(original, File.ReadAllBytes(path));
    }
    [Fact] public async Task PrivateZipHidesNamesAndUnwrapsAllOperations()
    {
        File.WriteAllText(At("very-secret-name.txt"), "private content");
        await PrivateZip.CreateAsync(new([At("very-secret-name.txt")], At("private.zip"), Password: "secret"));
        Assert.True(PrivateZip.IsPrivate(At("private.zip")));
        using (var zip = new ZipFile(At("private.zip"))) { Assert.Equal(1, zip.Count); Assert.Equal(PrivateZip.PayloadName, zip[0].Name); Assert.Equal(256, zip[0].AESKeySize); }
        Assert.DoesNotContain("very-secret-name", Encoding.UTF8.GetString(File.ReadAllBytes(At("private.zip"))));
        Assert.Throws<ArchiveEncryptedException>(() => new ArchiveService().OpenArchive(At("private.zip")));
        Assert.ThrowsAny<Exception>(() => new ArchiveService().OpenArchive(At("private.zip"), "wrong"));
        var entries = new ArchiveService().OpenArchive(At("private.zip"), "secret"); Assert.Equal("very-secret-name.txt", Assert.Single(entries).FileName);
        Assert.Equal(1, (await new ArchiveCheckService().CheckAsync(At("private.zip"), "secret")).Files);
        await new ArchiveService().ExtractToDirectoryAsync(At("private.zip"), At("private-out"), password: "secret");
        Assert.Equal("private content", File.ReadAllText(At("private-out/very-secret-name.txt")));
        await new ArchiveService().ExtractEntryAsync(At("private.zip"), "very-secret-name.txt", At("single.txt"), password: "secret");
        Assert.Equal("private content", File.ReadAllText(At("single.txt")));
        await new ArchiveService().ExtractEntriesAsync(At("private.zip"), At("selected"), ["very-secret-name.txt"], password: "secret");
        Assert.True(File.Exists(At("selected/very-secret-name.txt")));
        var preview = await SafeArchivePreview.ReadAsync(At("private.zip"), "very-secret-name.txt", "secret");
        Assert.Equal("private content", Encoding.UTF8.GetString(preview.Data));
    }
    [Fact] public async Task PrivateCreationRejectsMissingPasswordAndUnsafeDestination()
    {
        File.WriteAllText(At("source.txt"), "source");
        await Assert.ThrowsAnyAsync<ArgumentException>(() => PrivateZip.CreateAsync(new([At("source.txt")], At("private.zip"))));
        await Assert.ThrowsAnyAsync<IOException>(() => PrivateZip.CreateAsync(new([_root], At("private.zip"), Password: "secret")));
        Assert.False(File.Exists(At("private.zip")));
    }
    [Fact] public async Task RecoveryPreservesOriginalAndRejectsExistingDirectory()
    {
        var path = await Zip(); var original = File.ReadAllBytes(path);
        var result = await new ZipRecoveryService().RecoverAsync(path, At("recovered"));
        Assert.Equal(2, result.Files); Assert.Empty(result.Issues); Assert.False(result.UsedLocalHeaders);
        Assert.True(File.Exists(At("recovered/recovery-report.json"))); Assert.Equal(original, File.ReadAllBytes(path));
        await Assert.ThrowsAnyAsync<IOException>(() => new ZipRecoveryService().RecoverAsync(path, At("recovered")));
    }
    [Fact] public async Task RecoveryOfTruncatedCentralDirectoryUsesLocalHeaders()
    {
        var path = await Zip(); var bytes = File.ReadAllBytes(path); var offset = -1;
        for (var i = 0; i < bytes.Length - 4; i++) if (bytes.AsSpan(i,4).SequenceEqual(new byte[] { 80,75,1,2 })) { offset = i; break; }
        Assert.True(offset > 0); File.WriteAllBytes(path, bytes[..offset]);
        var result = await new ZipRecoveryService().RecoverAsync(path, At("local-recovered"));
        Assert.True(result.UsedLocalHeaders); Assert.Equal(2, result.Files);
    }
    [Fact] public async Task RecoverySkipsBadCrcAndKeepsGoodEntry()
    {
        var path = await Zip(); var bytes = File.ReadAllBytes(path);
        for (var i = 0; i < bytes.Length - 20; i++) if (bytes.AsSpan(i,4).SequenceEqual(new byte[] { 80,75,1,2 })) { bytes[i+16] ^= 1; break; }
        File.WriteAllBytes(path, bytes);
        var result = await new ZipRecoveryService().RecoverAsync(path, At("crc-recovered"));
        Assert.Equal(1, result.Files); Assert.Single(result.Issues); Assert.False(File.Exists(At("crc-recovered/first.txt")));
    }
    [Fact] public async Task RecoveryRejectsTraversalAndHonorsSizeCap()
    {
        using (var zip = new ZipOutputStream(File.Create(At("unsafe.zip"))))
        {
            zip.PutNextEntry(new ZipEntry("../escape.txt")); zip.Write(Encoding.UTF8.GetBytes("escape")); zip.CloseEntry();
            zip.PutNextEntry(new ZipEntry("safe.txt")); zip.Write(Encoding.UTF8.GetBytes("safe")); zip.CloseEntry(); zip.Finish();
        }
        var result = await new ZipRecoveryService().RecoverAsync(At("unsafe.zip"), At("safe-output"));
        Assert.Equal(1, result.Files); Assert.Single(result.Issues); Assert.False(File.Exists(At("escape.txt")));
        var path = await Zip(); var capped = await new ZipRecoveryService().RecoverAsync(path, At("capped"), maxBytes: 1);
        Assert.Equal(0, capped.Files); Assert.Equal(2, capped.Issues.Count);
    }
    [Fact] public async Task RecoveryCancelDoesNotCreateOutput()
    {
        var path = await Zip(); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ZipRecoveryService().RecoverAsync(path, At("cancelled"), token: cts.Token));
        Assert.False(Directory.Exists(At("cancelled")));
    }
    [Fact] public async Task SafePreviewIsBoundedAndRefusesExecutables()
    {
        var path = await Zip(); Assert.Equal("first-content", Encoding.UTF8.GetString((await SafeArchivePreview.ReadAsync(path, "first.txt")).Data));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => SafeArchivePreview.ReadAsync(path, "program.exe"));
        File.WriteAllBytes(At("huge.txt"), new byte[2 * 1024 * 1024 + 1]);
        await new ArchiveCreateService().CreateAsync(new([At("huge.txt")], At("huge.zip")));
        await Assert.ThrowsAnyAsync<IOException>(() => SafeArchivePreview.ReadAsync(At("huge.zip"), "huge.txt"));
    }
    [Theory][InlineData(936)][InlineData(65001)]
    public async Task LegacyChineseNamesRemainCorrectInPreviewRecoveryAndEditing(int codePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using (var zip = new ZipOutputStream(File.Create(At("legacy.zip")),StringCodec.FromCodePage(codePage)))
        {
            zip.PutNextEntry(new ZipEntry("中文资料.txt") { IsUnicodeText=false });
            zip.Write(Encoding.UTF8.GetBytes("content")); zip.CloseEntry(); zip.Finish();
        }
        Assert.Equal("中文资料.txt",Assert.Single(new ArchiveService().OpenArchive(At("legacy.zip"))).FileName);
        Assert.Equal("content",Encoding.UTF8.GetString((await SafeArchivePreview.ReadAsync(At("legacy.zip"),"中文资料.txt")).Data));
        Assert.Equal(1,(await new ZipRecoveryService().RecoverAsync(At("legacy.zip"),At("legacy-recovered"))).Files);
        Assert.True(File.Exists(At("legacy-recovered/中文资料.txt")));
        await new ZipEditService().EditAsync(At("legacy.zip"),new(Rename:new Dictionary<string,string>{["中文资料.txt"]="目录/改名.txt"}));
        Assert.Equal("目录/改名.txt",Assert.Single(new ArchiveService().OpenArchive(At("legacy.zip"))).FileName);
    }
    [Fact] public async Task EditingMixedZipPreservesWhichEntriesAreEncryptedAndLegacyAlgorithm()
    {
        using (var zip = new ZipOutputStream(File.Create(At("mixed.zip"))))
        {
            zip.Password="secret"; zip.PutNextEntry(new ZipEntry("encrypted.txt") { AESKeySize=0,IsUnicodeText=true });
            zip.Write(Encoding.UTF8.GetBytes("secret-content")); zip.CloseEntry();
            zip.Password=null; zip.PutNextEntry(new ZipEntry("public.txt") { IsUnicodeText=true });
            zip.Write(Encoding.UTF8.GetBytes("public-content")); zip.CloseEntry(); zip.Finish();
        }
        File.WriteAllText(At("addition.txt"),"addition");
        await new ZipEditService().EditAsync(At("mixed.zip"),new(AddFiles:[At("addition.txt")]),"secret");
        using var edited=new ZipFile(At("mixed.zip"));
        Assert.True(edited[edited.FindEntry("encrypted.txt",false)].IsCrypted);
        Assert.False(edited[edited.FindEntry("public.txt",false)].IsCrypted);
        Assert.True(edited[edited.FindEntry("addition.txt",false)].IsCrypted);
        Assert.All(edited.Cast<ZipEntry>(),e=>Assert.Equal(0,e.AESKeySize));
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
