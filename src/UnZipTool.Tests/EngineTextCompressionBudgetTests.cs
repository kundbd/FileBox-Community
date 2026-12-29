using System.Text;
using SharpCompress.Common;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class EngineTextCompressionBudgetTests
{
    [Fact]
    public async Task NormalZip_RepeatedLog_RemainsWithinOriginalSizeBudget()
    {
        var root = Path.Combine(Path.GetTempPath(), "filebox-text-budget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "text.log");
            var block = Encoding.UTF8.GetBytes("2026-10-11 INFO FILEBOX request completed; generated text and log benchmark.\n");
            using (var file = File.Create(source))
                for (var i = 0; i < 60000; i++) file.Write(block);
            using var baseline = new MemoryStream();
            using (var writer = WriterFactory.OpenWriter(baseline, ArchiveType.Zip,
                       new ZipWriterOptions(CompressionType.Deflate) { CompressionLevel = 6, LeaveStreamOpen = true }))
            using (var input = File.OpenRead(source))
                writer.Write("text.log", input, File.GetLastWriteTime(source));
            var output = Path.Combine(root, "candidate.zip");
            await new ArchiveCreateService().CreateAsync(new ArchiveCreateOptions([source], output,
                Format: ArchiveWriteFormat.Zip, Level: ArchiveCompressionLevel.Normal));
            Assert.True(new FileInfo(output).Length <= baseline.Length * 1.02,
                $"Standard ZIP grew beyond 2%: original={baseline.Length}, current={new FileInfo(output).Length}");
            // Use an independent framework ZIP reader, then compare every byte.
            using var archive = System.IO.Compression.ZipFile.OpenRead(output);
            var entry = Assert.Single(archive.Entries);
            using var extracted = entry.Open();
            using var actual = new MemoryStream();
            await extracted.CopyToAsync(actual);
            Assert.Equal(await File.ReadAllBytesAsync(source), actual.ToArray());
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
