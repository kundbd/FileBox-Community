using System.IO;
using System.Windows;
using UnZipTool.App;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 统一任务管理（处理记录 + 仅重试失败）的回归测试。
///
/// 这一组用例钉住的是几只容易写错、且写错了不会立刻被发现的行为：
/// · 四种模式都往同一份记录里写（操作类型 / 来源 / 目标 / 状态 / 原因 / 时间）；
/// · 失败原因必须是**完整原文**，成功项的结果位置必须真实存在；
/// · 「仅重试失败」只重跑失败项，成功项的记录与服务调用次数都不变；
/// · 重试仍要经过输出冲突确认；
/// · 取消时没轮到的项记「取消」而不是「成功」；
/// · 加密压缩的密码不保存，重试必须重新询问，取消确认则中止重试；
/// · 清空队列 / 改设置之后，重试仍用记录快照而不是偷用新参数；
/// · 图片合并 PDF 是整体任务，重试整体重做，不能拆成逐张。
///
/// 全部使用假服务，不碰真实用户目录，也不做真实压缩 / 转换。
/// </summary>
public sealed class ProcessingRecordsTests : IDisposable
{

    private readonly string _root;

    public ProcessingRecordsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-records-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        // 部分核心会取 Application.Current.Dispatcher；测试环境没有 UI，
        // 与 WorkModeTests / OutputConflictTests 一样建一个空壳（不会真的派发 UI 工作）。
        WpfTestApplication.Ensure();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }
        catch (Exception)
        {
            // 临时目录清理失败不影响测试结论
        }
    }

    // ───────────────────────── 夹具 ─────────────────────────

    private string Path_(string relative) => Path.Combine(_root, relative);

    private string WriteFile(string relative, string content)
    {
        var path = Path_(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static MainViewModel NewViewModel(
        IArchiveService? archive = null,
        IArchiveCreateService? create = null,
        IDocumentConverter? converter = null,
        IImageConverter? image = null,
        IOutputConflictProvider? conflict = null,
        ICompressionPasswordProvider? compressionPassword = null)
    {

        return new MainViewModel(
            archive ?? new FakeArchiveService(),
            create ?? new FakeCreateService(),
            converter ?? new FakeDocumentConverter(),
            image ?? new FakeImageConverter())
        {
            OutputConflictProvider = conflict,
            CompressionPasswordProvider = compressionPassword,
        };
    }

    // ═════════════════════ 解压：成功与失败记录 ═════════════════════

    [Fact]
    public async Task 解压成功_记录操作类型来源目标与可打开的结果位置()
    {
        var archive = WriteFile("包.zip", "archive");
        var output = Path_("解压输出");
        var service = new FakeArchiveService();
        var vm = NewViewModel(archive: service);

        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = output;

        await vm.ExtractHereCommand.ExecuteAsync(null);

        var record = Assert.Single(vm.ProcessingRecords);
        Assert.Equal(ProcessingOperation.Extract, record.Operation);
        Assert.Equal("解压", record.OperationText);
        Assert.Equal(archive, record.Source);
        Assert.Equal(output, record.Destination);
        Assert.Equal(ProcessingState.Success, record.State);
        Assert.Equal("成功", record.StateText);
        Assert.True(record.HasResult);               // 目录真实存在
        Assert.NotNull(record.FinishedAt);
        Assert.True(vm.HasProcessingRecords);
        Assert.Contains("成功 1", vm.ProcessingSummary);
    }

    [Fact]
    public async Task 解压失败_记录完整失败原因()
    {
        const string reason = "模拟损坏：中央目录无效（这是完整原文，不应被截断）";
        var archive = WriteFile("坏包.zip", "archive");
        var service = new FakeArchiveService { FailMessage = reason };
        var vm = NewViewModel(archive: service);

        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = Path_("解压输出");

        await vm.ExtractHereCommand.ExecuteAsync(null);

        var record = Assert.Single(vm.ProcessingRecords);
        Assert.Equal(ProcessingState.Failed, record.State);
        Assert.Equal(reason, record.Detail);
        Assert.False(record.HasResult);
    }

    [Fact]
    public async Task 三GiB条目能启动解压并生成普通处理记录()
    {
        var archive = WriteFile("大包.zip", "archive");
        var service = new FakeArchiveService();
        var vm = NewViewModel(archive: service);
        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = Path_("解压输出");

        // Simulate a large entry here. End-to-end tests cover real file I/O separately.
        vm.Entries.Add(new ArchiveEntryInfo("巨大.bin", 3L * 1024 * 1024 * 1024, 0, null));

        await vm.ExtractHereCommand.ExecuteAsync(null);

        var record = Assert.Single(vm.ProcessingRecords);
        Assert.Equal(ProcessingState.Success, record.State);
        Assert.DoesNotContain("免费额度", record.Detail);
        Assert.Single(service.ExtractedDirectories);
        Assert.False(vm.CanRetryProcessing);
        Assert.Single(vm.ProcessingRecords);
    }

    // ═════════════════════ 文档转换：仅重试失败 ═════════════════════

    [Fact]
    public async Task 仅重试失败_成功项不再调用服务且状态保持成功()
    {
        var first = WriteFile("a.docx", "a");
        var second = WriteFile("b.docx", "b");
        var converter = new FakeDocumentConverter();
        converter.FailOnce.Add(first);               // a 第一次失败，b 成功
        var vm = NewViewModel(converter: converter);
                vm.AddConvertFiles([first, second]);

        await vm.ConvertFilesCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.ProcessingRecords.Count);
        Assert.Equal(ProcessingState.Failed, vm.ProcessingRecords[0].State);
        Assert.Equal(ProcessingState.Success, vm.ProcessingRecords[1].State);
        Assert.True(vm.CanRetryProcessing);

        await vm.RetryProcessingCommand.ExecuteAsync(null);

        // 只重试失败项：b 只被调用过一次，a 被调用过两次。
        Assert.Equal(1, converter.Calls.Count(c => c.SourcePath == second));
        Assert.Equal(2, converter.Calls.Count(c => c.SourcePath == first));
        Assert.Equal(ProcessingState.Success, vm.ProcessingRecords[0].State);
        Assert.Equal(ProcessingState.Success, vm.ProcessingRecords[1].State);
        Assert.False(vm.CanRetryProcessing);          // 没有失败项了
        Assert.Contains("失败 0", vm.ProcessingSummary);
    }

    [Fact]
    public async Task 重试仍经过输出冲突确认_选择跳过时记录为跳过且不写入()
    {
        var source = WriteFile("a.docx", "a");
        var converter = new FakeDocumentConverter();
        converter.FailOnce.Add(source);
        var provider = new FakeConflictProvider(OutputConflictDecision.Skip);
        var vm = NewViewModel(converter: converter, conflict: provider);
        vm.AddConvertFiles([source]);

        await vm.ConvertFilesCommand.ExecuteAsync(null);
        Assert.Equal(ProcessingState.Failed, Assert.Single(vm.ProcessingRecords).State);

        // 失败之后目标位置出现了同名文件：重试必须先确认。
        WriteFile("a.pdf", "someone-else");

        await vm.RetryProcessingCommand.ExecuteAsync(null);

        var record = Assert.Single(vm.ProcessingRecords);
        Assert.Equal(ProcessingState.Skipped, record.State);
        Assert.Equal("输出文件已存在，未覆盖", record.Detail);
        Assert.Single(provider.Requests);
        Assert.Equal(OutputConflictKind.ExistingFile, provider.Requests[0].Kind);
        Assert.Single(converter.Calls);               // 没有再次调用转换服务
        Assert.Equal("someone-else", File.ReadAllText(Path_("a.pdf")));
    }

    [Fact]
    public async Task 取消时未处理项记录为取消_绝不记成成功()
    {
        var first = WriteFile("a.docx", "a");
        var second = WriteFile("b.docx", "b");
        WriteFile("a.pdf", "old-a");                  // 第一项即冲突

        var converter = new FakeDocumentConverter();
        var provider = new FakeConflictProvider(OutputConflictDecision.Cancel);
        var vm = NewViewModel(converter: converter, conflict: provider);
        vm.AddConvertFiles([first, second]);

        await vm.ConvertFilesCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.ProcessingRecords.Count);
        Assert.All(vm.ProcessingRecords, r => Assert.Equal(ProcessingState.Cancelled, r.State));
        Assert.DoesNotContain(vm.ProcessingRecords, r => r.State == ProcessingState.Success);
        Assert.Empty(converter.Calls);
        Assert.False(File.Exists(Path_("b.pdf")));
    }

    [Fact]
    public async Task 输出冲突选择跳过_记录为跳过()
    {
        var source = WriteFile("a.docx", "a");
        WriteFile("a.pdf", "old");

        var converter = new FakeDocumentConverter();
        var provider = new FakeConflictProvider(OutputConflictDecision.Skip);
        var vm = NewViewModel(converter: converter, conflict: provider);
        vm.AddConvertFiles([source]);

        await vm.ConvertFilesCommand.ExecuteAsync(null);

        var record = Assert.Single(vm.ProcessingRecords);
        Assert.Equal(ProcessingState.Skipped, record.State);
        Assert.Empty(converter.Calls);
        Assert.Equal("old", File.ReadAllText(Path_("a.pdf")));
    }

    [Fact]
    public async Task 清空队列并改设置后重试_仍用记录快照而不是新参数()
    {
        var source = WriteFile("a.docx", "a");
        var snapshotOutput = Path_("快照输出");
        var changedOutput = Path_("改后输出");
        Directory.CreateDirectory(snapshotOutput);
        Directory.CreateDirectory(changedOutput);

        var converter = new FakeDocumentConverter();
        converter.FailOnce.Add(source);
        var vm = NewViewModel(converter: converter);
        vm.ConvertOutputDirectory = snapshotOutput;
        vm.AddConvertFiles([source]);

        await vm.ConvertFilesCommand.ExecuteAsync(null);
        Assert.Equal(ProcessingState.Failed, Assert.Single(vm.ProcessingRecords).State);

        // 用户清空队列、改输出目录、改目标格式 —— 重试不能偷用这些新参数。
        vm.ConvertItems.Clear();
        vm.ConvertOutputDirectory = changedOutput;
        vm.ConvertTarget = DocumentTargetFormat.Txt;

        await vm.RetryProcessingCommand.ExecuteAsync(null);

        var retryCall = converter.Calls[^1];
        Assert.Equal(
            Path.Combine(snapshotOutput, "a.pdf"), retryCall.DestinationPath);
        Assert.Equal(ProcessingState.Success, Assert.Single(vm.ProcessingRecords).State);
        Assert.False(File.Exists(Path.Combine(changedOutput, "a.txt")));
    }

    // ═════════════════════ 压缩：密码不保存、重试重新确认 ═════════════════════

    [Fact]
    public async Task 加密压缩重试_重新询问密码且不复用旧密码_记录不含密码()
    {
        const string oldPassword = "旧密码-Old-123456";
        const string newPassword = "新密码-New-987654";
        var source = WriteFile("数据.txt", "source");

        var create = new FakeCreateService { FailFirst = true };
        var provider = new FakeCompressionPasswordProvider(
            new CompressionPasswordResponse(true, newPassword));
        var vm = NewViewModel(create: create, compressionPassword: provider);
        vm.AddSourcePaths([source]);
        vm.DestinationPath = Path_("输出.zip");
        vm.SetCompressionPassword(oldPassword);

        await vm.CreateArchiveCommand.ExecuteAsync(null);

        var record = Assert.Single(vm.ProcessingRecords);
        Assert.Equal(ProcessingState.Failed, record.State);
        Assert.Empty(provider.Calls);                                   // 首次失败不询问密码
        Assert.Null(vm.CompressionPassword);                            // 密码用完即清

        await vm.RetryProcessingCommand.ExecuteAsync(null);

        Assert.Single(provider.Calls);
        Assert.True(provider.Calls[0].IsRetry);
        Assert.Equal(2, create.Calls.Count);
        Assert.Equal(oldPassword, create.Calls[0].Password);
        Assert.Equal(newPassword, create.Calls[1].Password);            // 用的是重新确认的密码

        Assert.Equal(ProcessingState.Success, record.State);
        // 记录里任何字段都不该出现密码（这条是"不保存密码"的可观察断言）。
        Assert.DoesNotContain(oldPassword, record.Source + record.Destination + record.Detail);
        Assert.DoesNotContain(newPassword, record.Source + record.Destination + record.Detail);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "")]
    public async Task 加密压缩重试_用户取消密码确认时不写入且记录保持失败(bool confirmed, string? password)
    {
        var source = WriteFile("数据.txt", "source");
        var create = new FakeCreateService { FailFirst = true };
        var provider = new FakeCompressionPasswordProvider(
            new CompressionPasswordResponse(confirmed, password));
        var vm = NewViewModel(create: create, compressionPassword: provider);
        vm.AddSourcePaths([source]);
        vm.DestinationPath = Path_("输出.zip");
        vm.SetCompressionPassword("旧密码-123456");

        await vm.CreateArchiveCommand.ExecuteAsync(null);

        var record = Assert.Single(vm.ProcessingRecords);
        Assert.Equal(ProcessingState.Failed, record.State);

        await vm.RetryProcessingCommand.ExecuteAsync(null);

        Assert.Single(provider.Calls);
        Assert.Single(create.Calls);                 // 没有第二次写入
        Assert.Equal(ProcessingState.Failed, record.State);
        Assert.False(File.Exists(Path_("输出.zip")));
    }

    // ═════════════════════ 图片：合并 PDF 是整体任务 ═════════════════════

    [Fact]
    public async Task 合并PDF失败_整体任务只有一条记录_重试整体重做()
    {
        var first = WriteFile("一.png", "1");
        var second = WriteFile("二.png", "2");
        var image = new FakeImageConverter { FailMergeFirst = true };
        var vm = NewViewModel(image: image);
        vm.SelectedImageFormat = ImageTargetFormat.Pdf;
        vm.AddImageFiles([first, second]);

        await vm.ConvertImagesCommand.ExecuteAsync(null);

        var record = Assert.Single(vm.ProcessingRecords);
        Assert.Equal(ProcessingOperation.ConvertImage, record.Operation);
        Assert.Equal(ProcessingState.Failed, record.State);
        Assert.Single(image.MergeCalls);             // 整体合成，而不是逐张转
        Assert.Empty(image.ConvertCalls);

        await vm.RetryProcessingCommand.ExecuteAsync(null);

        Assert.Equal(2, image.MergeCalls.Count);     // 重试整体再来一次
        Assert.Single(vm.ProcessingRecords);
        Assert.Equal(ProcessingState.Success, record.State);
        Assert.True(record.HasResult);
        Assert.Empty(image.ConvertCalls);            // 仍然没有拆成逐张
    }

    // ═════════════════════ 假服务 ═════════════════════

    private sealed class FakeArchiveService : IArchiveService
    {
        public string? FailMessage { get; set; }
        public List<string> ExtractedDirectories { get; } = [];

        public bool IsSupportedFile(string filePath) => true;

        public IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path, string? password = null) => [];

        public Task ExtractToDirectoryAsync(
            string archivePath, string destDir, IProgress<double>? progress = null,
            CancellationToken cancellationToken = default, string? password = null)
        {
            ExtractedDirectories.Add(destDir);

            if (FailMessage is not null)
            {
                return Task.FromException(new ArchiveServiceException(FailMessage));
            }

            Directory.CreateDirectory(destDir);
            File.WriteAllText(Path.Combine(destDir, "解出来的.txt"), "x");
            return Task.CompletedTask;
        }

        public Task ExtractEntryAsync(
            string archivePath, string entryKey, string destFilePath,
            CancellationToken cancellationToken = default, string? password = null)
            => Task.CompletedTask;

        public Task ExtractEntriesAsync(
            string archivePath, string destDir, IReadOnlyCollection<string> entryKeys,
            IProgress<double>? progress = null, CancellationToken cancellationToken = default,
            string? password = null)
        {
            ExtractedDirectories.Add(destDir);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCreateService : IArchiveCreateService
    {
        private int _calls;

        public bool FailFirst { get; set; }
        public List<ArchiveCreateOptions> Calls { get; } = [];

        public Task<ArchiveCreateResult> CreateAsync(
            ArchiveCreateOptions options, IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(options);

            if (FailFirst && _calls++ == 0)
            {
                return Task.FromException<ArchiveCreateResult>(
                    new ArchiveServiceException("模拟压缩失败"));
            }

            File.WriteAllText(options.DestinationPath, "created");
            return Task.FromResult(
                new ArchiveCreateResult(options.DestinationPath, 1, 100, 80));
        }

        public (int FileCount, long TotalBytes) EstimateWorkload(
            IReadOnlyList<string> sourcePaths, CancellationToken cancellationToken = default)
            => (sourcePaths.Count, 100);
    }

    private sealed class FakeConverterEngine : IConverterEngine
    {
        public ConverterEngine Kind => ConverterEngine.LibreOffice;
        public bool IsAvailable => true;
        public string UnavailableReason => string.Empty;

        public Task ConvertAsync(ConvertOptions options, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class FakeDocumentConverter : IDocumentConverter
    {
        private readonly FakeConverterEngine _engine = new();

        /// <summary>第一次调用会失败的源文件（集合内元素用掉即移除）。</summary>
        public HashSet<string> FailOnce { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<ConvertOptions> Calls { get; } = [];

        public ConverterEngine ActiveEngine => ConverterEngine.LibreOffice;

        public IReadOnlyList<ConverterEngine> AvailableEngineKinds { get; } =
            [ConverterEngine.LibreOffice];

        public bool IsAvailable => true;
        public string UnavailableReason => string.Empty;
        public string CapabilitySummary => "LibreOffice";

        public IConverterEngine? TrySelectEngine(string sourcePath) => _engine;

        public Task<ConvertResult> ConvertAsync(
            ConvertOptions options, CancellationToken cancellationToken = default)
        {
            Calls.Add(options);

            if (FailOnce.Remove(options.SourcePath))
            {
                return Task.FromException<ConvertResult>(
                    new InvalidOperationException("模拟转换失败：" + Path.GetFileName(options.SourcePath)));
            }

            File.WriteAllText(options.DestinationPath, "converted");
            return Task.FromResult(
                new ConvertResult(options.DestinationPath, ConverterEngine.LibreOffice, TimeSpan.Zero));
        }
    }

    private sealed class FakeImageConverter : IImageConverter
    {
        private int _mergeCalls;

        public bool FailMergeFirst { get; set; }
        public List<ImageConvertOptions> ConvertCalls { get; } = [];
        public List<IReadOnlyList<string>> MergeCalls { get; } = [];

        public bool CanRead(string path) => true;

        public ImageConvertResult Convert(ImageConvertOptions options)
        {
            ConvertCalls.Add(options);
            File.WriteAllText(options.DestinationPath, "image");
            return new ImageConvertResult(options.DestinationPath, 10, 10, 100, 80);
        }

        public ImageConvertResult MergeToPdf(IReadOnlyList<string> sourcePaths, string destinationPath)
        {
            MergeCalls.Add(sourcePaths);

            if (FailMergeFirst && _mergeCalls++ == 0)
            {
                throw new InvalidOperationException("模拟合并 PDF 失败");
            }

            File.WriteAllText(destinationPath, "pdf");
            return new ImageConvertResult(destinationPath, 10, 10, 100, 80);
        }
    }

    private sealed class FakeConflictProvider(params OutputConflictDecision[] decisions)
        : IOutputConflictProvider
    {
        private readonly Queue<OutputConflictDecision> _decisions = new(decisions);

        public List<OutputConflictRequest> Requests { get; } = [];

        public OutputConflictDecision RequestDecision(OutputConflictRequest request)
        {
            Requests.Add(request);
            // 脚本用完后按"取消"兜底：测试里最安全、也最接近真实默认值。
            return _decisions.Count > 0 ? _decisions.Dequeue() : OutputConflictDecision.Cancel;
        }
    }

    private sealed class FakeCompressionPasswordProvider : ICompressionPasswordProvider
    {
        private readonly Queue<CompressionPasswordResponse> _responses;

        public FakeCompressionPasswordProvider(params CompressionPasswordResponse[] responses)
            => _responses = new Queue<CompressionPasswordResponse>(responses);

        public List<CompressionPasswordRequest> Calls { get; } = [];

        public CompressionPasswordResponse RequestCompressionPassword(CompressionPasswordRequest request)
        {
            Calls.Add(request);
            return _responses.Count > 0
                ? _responses.Dequeue()
                : new CompressionPasswordResponse(false, null);
        }
    }
}
