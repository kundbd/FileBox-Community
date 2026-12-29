using System.IO.Compression;
using System.Security.Cryptography;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;
using UnZipTool.Core.Models;
namespace UnZipTool.Tests;

public sealed class RealOperationsTests
{
    [Fact]
    public async Task ImageTaskProducesRealJpegAndPreservesOriginalBmp()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "pixel.bmp");
            using (var writer = new BinaryWriter(File.Create(source)))
            {
                writer.Write((ushort)0x4D42); writer.Write(58); writer.Write(0); writer.Write(54);
                writer.Write(40); writer.Write(1); writer.Write(1); writer.Write((ushort)1); writer.Write((ushort)24);
                writer.Write(0); writer.Write(4); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
                writer.Write(new byte[] { 255, 255, 255, 0 });
            }
            var original = File.ReadAllBytes(source);

            using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), imageConverter: new ImageConverter());
            var task = new ScheduledTaskItem("image", "image", new(ScheduledTaskKind.ConvertImage, [source], Path.Combine(root, "converted")));
            scheduler.Enqueue(task); await Complete(task);
            var result = File.ReadAllBytes(Directory.EnumerateFiles(task.Input.DestinationPath).Single());
            Assert.Equal(0xFF, result[0]); Assert.Equal(0xD8, result[1]);
            Assert.Equal(original, File.ReadAllBytes(source));
            Assert.Empty(Directory.EnumerateFiles(task.Input.DestinationPath, "*.partial*"));
        }
        finally { Directory.Delete(root, true); }
    }
    private static async Task Complete(ScheduledTaskItem item)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (item.State is not (ScheduledTaskState.Succeeded or ScheduledTaskState.Failed or ScheduledTaskState.Canceled)) await Task.Delay(20, timeout.Token);
        Assert.True(item.State == ScheduledTaskState.Succeeded, item.ErrorMessage);
    }

    [Fact]
    public async Task CompressionAndExtractionUseRealEnginesAndIndependentOutputs()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {

            var source = Path.Combine(root, "中文.txt"); File.WriteAllText(source, new string('文', 4096));
            var archive = Path.Combine(root, "input.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create)) zip.CreateEntryFromFile(source, "中文.txt");
            using var scheduler = new CrossModeTaskScheduler(new ArchiveService(), new ArchiveCreateService());
            var extracting = new ScheduledTaskItem("extract", "extract", new(ScheduledTaskKind.Extract, [archive], Path.Combine(root, "extracted")));
            var compressing = new ScheduledTaskItem("compress", "compress", new(ScheduledTaskKind.Compress, [source], Path.Combine(root, "created.zip")));
            scheduler.Enqueue(extracting); scheduler.Enqueue(compressing);
            await Task.WhenAll(Complete(extracting), Complete(compressing));
            Assert.Equal(SHA256.HashData(File.ReadAllBytes(source)), SHA256.HashData(File.ReadAllBytes(Path.Combine(root, "extracted", "中文.txt"))));
            using var created = ZipFile.OpenRead(compressing.Input.DestinationPath);
            using var result = created.Entries.Single().Open();
            using var memory = new MemoryStream(); await result.CopyToAsync(memory);
            Assert.Equal(SHA256.HashData(File.ReadAllBytes(source)), SHA256.HashData(memory.ToArray()));
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class PdfFixtureConverter : IDocumentConverter
    {
        public ConverterEngine ActiveEngine => ConverterEngine.LibreOffice;
        public IReadOnlyList<ConverterEngine> AvailableEngineKinds => [ConverterEngine.LibreOffice];
        public bool IsAvailable => true;
        public string UnavailableReason => "";
        public string CapabilitySummary => "QA";
        public IConverterEngine? TrySelectEngine(string source) => null;
        public Task<ConvertResult> ConvertAsync(ConvertOptions options, CancellationToken cancellationToken = default)
        {
            File.WriteAllText(options.DestinationPath, "%PDF-QA");
            return Task.FromResult(new ConvertResult(options.DestinationPath, ConverterEngine.LibreOffice, TimeSpan.Zero));
        }
    }

    [Fact]
    public async Task WorkflowConversionNeverOverwritesSameNamedArchivePdf()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "source"); Directory.CreateDirectory(source);
            var archive = Path.Combine(source, "input.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(zip.CreateEntry("report.docx").Open())) writer.Write("fixture doc");
                using (var writer = new StreamWriter(zip.CreateEntry("report.pdf").Open())) writer.Write("existing PDF must survive");
            }

            var options = new WorkflowOptions { SourceDirectory = source, OutputDirectory = Path.Combine(root, "out"), EnableConvertDocsToPdf = true };
            var run = WorkflowEngine.CreateRunRecord(archive, options);
            var engine = new WorkflowEngine(new ArchiveService(), documentConverter: new PdfFixtureConverter());
            await engine.ExecuteRunAsync(run, options, new TaskPauseController(), CancellationToken.None);
            Assert.Equal(ScheduledTaskState.Succeeded, run.OverallState);
            Assert.Equal("existing PDF must survive", File.ReadAllText(Path.Combine(run.TaskSubdirectory, "report.pdf")));
            Assert.Equal("%PDF-QA", File.ReadAllText(Path.Combine(run.TaskSubdirectory, "converted", "documents", "report.docx.pdf")));
        }
        finally { Directory.Delete(root, true); }
    }
}
