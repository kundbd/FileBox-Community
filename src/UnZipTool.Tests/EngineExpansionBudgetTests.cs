using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class EngineExpansionBudgetTests
{
    [Fact]
    public async Task ImplausibleZipExpansion_IsRejectedBeforePublishingWithExplicitLimitReason()
    {
        var root = Path.Combine(Path.GetTempPath(), "filebox-expansion-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var archivePath = Path.Combine(root, "bomb.zip");
            using (var stream = File.Create(archivePath))
            using (var writer = new ZipArchive(stream, ZipArchiveMode.Create))
            using (var entry = writer.CreateEntry("payload.bin", CompressionLevel.NoCompression).Open())
                entry.Write(new byte[] { 1, 2, 3, 4 });
            var bytes = File.ReadAllBytes(archivePath);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(22), 300 * 1024 * 1024);
            var central = -1;
            for (var i = 30; i < bytes.Length - 4; i++)
                if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) == 0x02014b50) { central = i; break; }
            Assert.True(central > 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(central + 24), 300 * 1024 * 1024);
            File.WriteAllBytes(archivePath, bytes);
            var output = Path.Combine(root, "out");
            var error = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
                new ArchiveService().ExtractToDirectoryAsync(archivePath, output));
            Assert.Contains("压缩比上限", error.InnerException!.Message);
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Budget_AccumulatesAcrossFilesAndRejectsBeforeLimitIsExceeded()
    {
        var type = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchiveExpansionBudget", throwOnError: true)!;
        var budget = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null, args: [100L, 1000L, 10L], culture: null)!;
        var consume = type.GetMethod("Consume", BindingFlags.Instance | BindingFlags.Public)!;
        consume.Invoke(budget, [600L]);
        var error = Assert.Throws<TargetInvocationException>(() => consume.Invoke(budget, [401L]));
        Assert.IsAssignableFrom<IOException>(error.InnerException);
    }
}
