using System.IO;
using System.Windows;
using UnZipTool.App.ViewModels;
using UnZipTool.App.Models;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 输出同名冲突的隔离 ViewModel 测试（**不碰真实用户目录**，全部在临时目录里）。
///
/// 这一组用例钉住"防止静默覆盖"的核心约定：
/// · 没有注册确认回调时，默认**不覆盖**（跳过，不写入）；
/// · 用户选择"跳过" → 这一项不写，也不删除源文件；
/// · 用户选择"取消" → 停止后续项，同样不写；
/// · 只有显式选择"替换"才允许覆盖；
/// · 目标不存在时不打扰用户；
/// · 用户**显式输入 / 选择**的输出目录不存在 → 操作前提醒"未找到对应文件夹"（可确认新建）；
/// · 应用自动填的**默认输出目录**不存在 → 不打扰用户，保持既有自动创建逻辑。
///
/// 用假的解压 / 压缩 / 转换服务，验证的是 ViewModel 的判定与分支，
/// 不涉及 Core 的真实文件写入。
/// </summary>
public sealed class OutputConflictTests : IDisposable
{
    private readonly string _root;

    public OutputConflictTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-conflict-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        // WPF 的 ViewModel 在若干路径上会取 Application.Current.Dispatcher；没有就建一个空壳，
        // 与 WorkModeTests 的做法一致（不会真的派发任何 UI 工作）。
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

    [Fact]
    public void 分卷第一卷缺失_仍发现后续分卷冲突()
    {
        var later = WriteFile("输出.zip.002", "keep");
        WriteFile("输出.zip.part", "unrelated");
        Assert.Equal(later, MainViewModel.ExistingArchiveOutput(Path_("输出.zip"), true));
        Assert.Null(MainViewModel.ExistingArchiveOutput(Path_("输出.zip"), false));
        Assert.Equal("keep", File.ReadAllText(later));
    }

    [Fact]
    public async Task 同名确认期间锁住操作_退出后恢复()
    {
        var source = WriteFile("数据.txt", "source");
        var target = WriteFile("包.zip", "old");
        var provider = new FakeConflictProvider(OutputConflictDecision.Skip);
        var vm = NewViewModel(conflict: provider);
        vm.AddSourcePaths([source]);
        vm.DestinationPath = target;
        provider.OnRequest = () =>
        {
            Assert.True(vm.IsBusy);
            Assert.False(vm.CreateArchiveCommand.CanExecute(null));
        };
        await vm.CreateArchiveCommand.ExecuteAsync(null);
        Assert.False(vm.IsBusy);
        Assert.Single(provider.Requests);
        Assert.Equal("old", File.ReadAllText(target));
    }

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
        IMissingOutputDirectoryProvider? missing = null)
    {

        return new MainViewModel(
            archive ?? new FakeArchiveService(),
            create ?? new FakeCreateService(),
            converter ?? new FakeDocumentConverter(),
            image ?? new FakeImageConverter())
        {
            OutputConflictProvider = conflict,
            MissingOutputDirectoryProvider = missing,
        };
    }

    private static (List<ExtractionResult> Results, List<string> Messages) Capture(MainViewModel vm)
    {
        var results = new List<ExtractionResult>();
        var messages = new List<string>();
        vm.ExtractionCompleted += (_, e) =>
        {
            results.Add(e.Result);
            messages.Add(e.Message);
        };

        return (results, messages);
    }

    [Theory]
    [InlineData(OutputConflictDecision.Skip, BatchItemState.Skipped)]
    [InlineData(OutputConflictDecision.Cancel, BatchItemState.Cancelled)]
    public async Task RetryOfFailedBatchItemStillAsksBeforeWriting(
        OutputConflictDecision decision, BatchItemState expected)
    {
        var directory = Directory.CreateTempSubdirectory("FileBox-BatchRetry-");
        try
        {
            var zip = Path.Combine(directory.FullName, "batch.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry("file.txt").Open()))
                writer.Write("incoming");
            var conflict = new FakeConflictProvider(decision);
            var model = new MainViewModel { OutputConflictProvider = conflict };
            var item = new BatchArchiveItem(zip) { State = BatchItemState.Failed };
            model.BatchItems.Add(item);
            Directory.CreateDirectory(item.OutputDirectory);
            var existing = Path.Combine(item.OutputDirectory, "file.txt");
            File.WriteAllText(existing, "original");

            await model.RetryBatchArchiveAsync(item);
            Assert.Single(conflict.Requests);
            Assert.Equal(expected, item.State);
            Assert.Equal("original", File.ReadAllText(existing));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("full", "created")]
    [InlineData("selected", "created")]
    [InlineData("retry", "created")]
    [InlineData("full", "changed")]
    [InlineData("selected", "changed")]
    [InlineData("retry", "changed")]
    [InlineData("full", "unchanged")]
    [InlineData("selected", "unchanged")]
    [InlineData("retry", "unchanged")]
    public async Task ConfirmingExistingDirectoryIsNotConsentToOverwriteALaterFile(string mode, string mutation)
    {
        Task? execution = null;
        WpfTestApplication.Invoke(() => execution = ExerciseConfirmationAsync(mode, mutation));
        await execution!;
    }

    private async Task ExerciseConfirmationAsync(string mode, string mutation)
    {
        var source = Path.Combine(_root, "incoming.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(source, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("sub/file.txt").Open()))
            writer.Write("incoming");
        var item = new BatchArchiveItem(source) { State = BatchItemState.Failed };
        var destination = item.OutputDirectory;
        Directory.CreateDirectory(Path.Combine(destination, "sub"));
        var unrelated = Path.Combine(destination, "unrelated.txt");
        var existing = Path.Combine(destination, "sub", "file.txt");
        File.WriteAllText(unrelated, "keep me");
        if (mutation != "created") File.WriteAllText(existing, "original");
        var conflict = new FakeConflictProvider(OutputConflictDecision.Replace)
        {
            OnRequest = () =>
            {
                if (mutation != "unchanged") File.WriteAllText(existing, "external edit");
            }
        };
        var model = new MainViewModel { OutputConflictProvider = conflict };
        if (mode == "retry")
        {
            model.BatchItems.Add(item);
            await model.RetryBatchArchiveAsync(item);
        }
        else
        {
            await model.LoadFileAsync(source);
            model.OutputDirectory = destination;
            if (mode == "selected") await model.ExtractSelectedAsync([model.Entries.Single().FileName]);
            else await model.ExtractHereCommand.ExecuteAsync(null);
        }

        Assert.Single(conflict.Requests);
        Assert.Equal("keep me", File.ReadAllText(unrelated));
        Assert.Equal(mutation == "unchanged" ? "incoming" : "external edit", File.ReadAllText(existing));
        Assert.Empty(Directory.EnumerateFiles(destination, ".filebox-pending-*", SearchOption.AllDirectories));
        Assert.False(model.IsBusy);
        Assert.True(File.Exists(source));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangesToOutputOrVolumeSetDuringConfirmationArePreserved(bool split)
    {
        var source = Path.Combine(_root, "source.txt");
        File.WriteAllText(source, "input");
        var target = Path.Combine(_root, "output.zip");
        string first = split ? target + ".001" : target;
        string affected = split ? target + ".002" : target;
        byte[] old = new byte[16 * 1024];
        File.WriteAllBytes(first, old);
        var confirm = new FakeConflictProvider(OutputConflictDecision.Replace)
        {
            OnRequest = () => File.WriteAllText(affected, "external edit")
        };
        var model = new MainViewModel { OutputConflictProvider = confirm };
        model.AddSourcePaths([source]);
        model.SelectedVolumeSize = split ? ArchiveVolumeSize.Mb10 : ArchiveVolumeSize.None;
        model.DestinationPath = target;
        await model.CreateArchiveCommand.ExecuteAsync(null);
        var request = Assert.Single(confirm.Requests);
        Assert.Equal(split ? 1 : 0, request.AffectedVolumes.Count);
        Assert.True(File.Exists(affected));
        Assert.Equal("external edit", File.ReadAllText(affected));
        if (split) Assert.Equal(old, File.ReadAllBytes(first));
        Assert.False(model.IsBusy);
    }

    private sealed class FakeConflictProvider(params OutputConflictDecision[] decisions)
        : IOutputConflictProvider
    {
        private readonly Queue<OutputConflictDecision> _decisions = new(decisions);

        public List<OutputConflictRequest> Requests { get; } = [];
        public Action? OnRequest { get; set; }

        public OutputConflictDecision RequestDecision(OutputConflictRequest request)
        {
            OnRequest?.Invoke();
            Requests.Add(request);
            // 脚本用完后一律按"取消"兜底：测试里最安全、也最接近真实默认值。
            return _decisions.Count > 0 ? _decisions.Dequeue() : OutputConflictDecision.Cancel;
        }
    }

    /// <summary>
    /// 用户显式输出目录不存在时的假提醒入口：按脚本返回"新建 / 取消"，
    /// 脚本用完后一律按"取消"兜底（与真实对话框关闭时的默认结果一致）。
    /// </summary>
    private sealed class FakeMissingDirectoryProvider(params bool[] answers) : IMissingOutputDirectoryProvider
    {
        private readonly Queue<bool> _answers = new(answers);

        public List<(string Directory, string Operation)> Requests { get; } = [];

        public bool ConfirmCreateDirectory(string directory, string operation)
        {
            Requests.Add((directory, operation));
            return _answers.Count > 0 && _answers.Dequeue();
        }
    }

    private sealed class FakeArchiveService : IArchiveService
    {
        public List<string> ExtractedDirectories { get; } = [];

        public bool IsSupportedFile(string filePath) => true;

        public IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path, string? password = null) => [];

        public Task ExtractToDirectoryAsync(
            string archivePath, string destDir, IProgress<double>? progress = null,
            CancellationToken cancellationToken = default, string? password = null)
        {
            ExtractedDirectories.Add(destDir);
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
        public List<string> Destinations { get; } = [];

        public Task<ArchiveCreateResult> CreateAsync(
            ArchiveCreateOptions options, IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Destinations.Add(options.DestinationPath);
            File.WriteAllText(options.DestinationPath, "created");
            return Task.FromResult(
                new ArchiveCreateResult(options.DestinationPath, 1, 100, 80));
        }

        public (int FileCount, long TotalBytes) EstimateWorkload(
            IReadOnlyList<string> sourcePaths, CancellationToken cancellationToken = default)
            => (1, 100);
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

        public ConverterEngine ActiveEngine => ConverterEngine.LibreOffice;

        public IReadOnlyList<ConverterEngine> AvailableEngineKinds { get; } =
            [ConverterEngine.LibreOffice];

        public bool IsAvailable => true;

        public string UnavailableReason => string.Empty;

        public string CapabilitySummary => "LibreOffice";

        public List<string> ConvertedSources { get; } = [];

        public IConverterEngine? TrySelectEngine(string sourcePath) => _engine;

        public Task<ConvertResult> ConvertAsync(
            ConvertOptions options, CancellationToken cancellationToken = default)
        {
            ConvertedSources.Add(options.SourcePath);
            File.WriteAllText(options.DestinationPath, "converted");
            return Task.FromResult(
                new ConvertResult(options.DestinationPath, ConverterEngine.LibreOffice, TimeSpan.Zero));
        }
    }

    private sealed class FakeImageConverter : IImageConverter
    {
        public List<string> ConvertedSources { get; } = [];

        public bool CanRead(string path) => true;

        public ImageConvertResult Convert(ImageConvertOptions options)
        {
            ConvertedSources.Add(options.SourcePath);
            File.WriteAllText(options.DestinationPath, "image");
            return new ImageConvertResult(options.DestinationPath, 10, 10, 100, 80);
        }

        public ImageConvertResult MergeToPdf(IReadOnlyList<string> sourcePaths, string destinationPath)
        {
            ConvertedSources.AddRange(sourcePaths);
            File.WriteAllText(destinationPath, "pdf");
            return new ImageConvertResult(destinationPath, 10, 10, 100, 80);
        }
    }

    // ───────────────────────── 纯规则：目录是否已有内容 ─────────────────────────

    [Fact]
    public void 目录内容探测_只认一层且不因不存在而报错()
    {
        Assert.False(MainViewModel.DirectoryHasEntries(Path_(@"不存在")));

        var empty = Directory.CreateDirectory(Path_(@"空目录")).FullName;
        Assert.False(MainViewModel.DirectoryHasEntries(empty));

        var filled = Directory.CreateDirectory(Path_(@"有内容")).FullName;
        File.WriteAllText(Path.Combine(filled, "a.txt"), "a");
        Assert.True(MainViewModel.DirectoryHasEntries(filled));
    }

    // ───────────────────────── 压缩 ─────────────────────────

    [Fact]
    public async Task 压缩_目标已存在_未注册确认时默认跳过且不覆盖()
    {
        var source = WriteFile("数据.txt", "source");
        var target = WriteFile("包.zip", "old");
        var create = new FakeCreateService();
        var vm = NewViewModel(create: create);

        vm.AddSourcePaths([source]);
        vm.DestinationPath = target;
        var (results, messages) = Capture(vm);

        await vm.CreateArchiveCommand.ExecuteAsync(null);

        Assert.Empty(create.Destinations);
        Assert.Equal("old", File.ReadAllText(target));   // 没有被覆盖
        Assert.True(File.Exists(source));                // 源文件没有被删除
        Assert.Equal([ExtractionResult.Skipped], results);
        Assert.Contains("已跳过", messages[0]);
    }

    [Fact]
    public async Task 压缩_选择跳过_不写入且源文件保留()
    {
        var source = WriteFile("数据.txt", "source");
        var target = WriteFile("包.zip", "old");
        var create = new FakeCreateService();
        var provider = new FakeConflictProvider(OutputConflictDecision.Skip);
        var vm = NewViewModel(create: create, conflict: provider);

        vm.AddSourcePaths([source]);
        vm.DestinationPath = target;
        var (results, _) = Capture(vm);

        await vm.CreateArchiveCommand.ExecuteAsync(null);

        Assert.Empty(create.Destinations);
        Assert.Equal("old", File.ReadAllText(target));
        Assert.True(File.Exists(source));
        Assert.Single(provider.Requests);
        Assert.Equal(OutputConflictKind.ExistingFile, provider.Requests[0].Kind);
        Assert.Equal([ExtractionResult.Skipped], results);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 压缩_选择取消_不写入()
    {
        var source = WriteFile("数据.txt", "source");
        var target = WriteFile("包.zip", "old");
        var create = new FakeCreateService();
        var provider = new FakeConflictProvider(OutputConflictDecision.Cancel);
        var vm = NewViewModel(create: create, conflict: provider);

        vm.AddSourcePaths([source]);
        vm.DestinationPath = target;
        var (results, _) = Capture(vm);

        await vm.CreateArchiveCommand.ExecuteAsync(null);

        Assert.Empty(create.Destinations);
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Equal([ExtractionResult.Cancelled], results);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 压缩_选择替换_才真正覆盖()
    {
        var source = WriteFile("数据.txt", "source");
        var target = WriteFile("包.zip", "old");
        var create = new FakeCreateService();
        var provider = new FakeConflictProvider(OutputConflictDecision.Replace);
        var vm = NewViewModel(create: create, conflict: provider);

        vm.AddSourcePaths([source]);
        vm.DestinationPath = target;
        var (results, _) = Capture(vm);

        await vm.CreateArchiveCommand.ExecuteAsync(null);

        Assert.Equal([target], create.Destinations);
        Assert.Equal("created", File.ReadAllText(target));
        Assert.Equal([ExtractionResult.Success], results);
    }

    [Fact]
    public async Task 压缩_目标不存在时无需确认()
    {
        var source = WriteFile("数据.txt", "source");
        var target = Path_("新包.zip");
        var create = new FakeCreateService();
        var provider = new FakeConflictProvider();
        var vm = NewViewModel(create: create, conflict: provider);

        vm.AddSourcePaths([source]);
        vm.DestinationPath = target;

        await vm.CreateArchiveCommand.ExecuteAsync(null);

        Assert.Equal([target], create.Destinations);
        Assert.Empty(provider.Requests);
    }

    // ───────────────────────── 解压 ─────────────────────────

    [Fact]
    public async Task 解压_输出目录已有内容_未注册确认时默认不写入()
    {
        var archive = WriteFile("包.zip", "archive");
        var output = Directory.CreateDirectory(Path_("解压输出")).FullName;
        var leftover = Path.Combine(output, "上次的残留.txt");
        File.WriteAllText(leftover, "keep");

        var service = new FakeArchiveService();
        var vm = NewViewModel(archive: service);
        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = output;
        var (results, messages) = Capture(vm);

        await vm.ExtractHereCommand.ExecuteAsync(null);

        Assert.Empty(service.ExtractedDirectories);
        Assert.Equal("keep", File.ReadAllText(leftover));
        Assert.Equal([ExtractionResult.Skipped], results);
        Assert.Contains("已跳过", messages[0]);
    }

    [Fact]
    public async Task 解压_选择继续才真的解压()
    {
        var archive = WriteFile("包.zip", "archive");
        var output = Directory.CreateDirectory(Path_("解压输出")).FullName;
        var leftover = Path.Combine(output, "上次的残留.txt");
        File.WriteAllText(leftover, "keep");

        var service = new FakeArchiveService();
        var provider = new FakeConflictProvider(OutputConflictDecision.Replace);
        var vm = NewViewModel(archive: service, conflict: provider);
        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = output;
        var (results, _) = Capture(vm);

        await vm.ExtractHereCommand.ExecuteAsync(null);

        Assert.Equal([output], service.ExtractedDirectories);
        Assert.Equal([ExtractionResult.Success], results);
        Assert.Equal(OutputConflictKind.ExistingDirectoryContent, provider.Requests[0].Kind);
    }

    [Fact]
    public async Task 解压_输出目录已有内容_选择取消时不写入()
    {
        var archive = WriteFile("包.zip", "archive");
        var output = Directory.CreateDirectory(Path_("解压输出")).FullName;
        File.WriteAllText(Path.Combine(output, "上次的残留.txt"), "keep");

        var service = new FakeArchiveService();
        var provider = new FakeConflictProvider(OutputConflictDecision.Cancel);
        var vm = NewViewModel(archive: service, conflict: provider);
        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = output;
        var (results, _) = Capture(vm);

        await vm.ExtractHereCommand.ExecuteAsync(null);

        Assert.Empty(service.ExtractedDirectories);
        Assert.Equal([ExtractionResult.Cancelled], results);
    }

    [Fact]
    public async Task 解压_空输出目录不确认直接解压()
    {
        var archive = WriteFile("包.zip", "archive");
        var output = Directory.CreateDirectory(Path_("空输出")).FullName;

        var service = new FakeArchiveService();
        var provider = new FakeConflictProvider();
        var vm = NewViewModel(archive: service, conflict: provider);
        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = output;

        await vm.ExtractHereCommand.ExecuteAsync(null);

        Assert.Equal([output], service.ExtractedDirectories);
        Assert.Empty(provider.Requests);
    }

    // ───────────────────────── 输出目录不存在（用户显式输入） ─────────────────────────

    [Fact]
    public async Task 解压_显式输出目录不存在_用户取消_不提醒后不写入也不建目录()
    {
        var archive = WriteFile("包.zip", "archive");
        var output = Path_("用户手输的目录");
        var service = new FakeArchiveService();
        var missing = new FakeMissingDirectoryProvider(false);
        var vm = NewViewModel(archive: service, missing: missing);
        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = output;
        var (results, messages) = Capture(vm);

        await vm.ExtractHereCommand.ExecuteAsync(null);

        // 提醒确实发生了，而且发生在写入之前。
        Assert.Single(missing.Requests);
        Assert.Equal(output, missing.Requests[0].Directory);
        Assert.Equal("解压", missing.Requests[0].Operation);

        Assert.Empty(service.ExtractedDirectories);
        Assert.False(Directory.Exists(output));
        Assert.Equal([ExtractionResult.Cancelled], results);
        Assert.Contains("未找到对应文件夹", messages[0]);
    }

    [Fact]
    public async Task 解压_显式输出目录不存在_用户确认新建_继续解压并建目录()
    {
        var archive = WriteFile("包.zip", "archive");
        var output = Path_("用户手输的目录");
        var service = new FakeArchiveService();
        var missing = new FakeMissingDirectoryProvider(true);
        var vm = NewViewModel(archive: service, missing: missing);
        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = output;
        var (results, _) = Capture(vm);

        await vm.ExtractHereCommand.ExecuteAsync(null);

        Assert.Single(missing.Requests);
        Assert.Equal([output], service.ExtractedDirectories);
        Assert.True(Directory.Exists(output));
        Assert.Equal([ExtractionResult.Success], results);
    }

    [Fact]
    public async Task 解压_默认输出目录不存在_不提醒且按既有逻辑自动创建()
    {
        var archive = WriteFile("包.zip", "archive");
        var service = new FakeArchiveService();

        // 一律回答"不新建"：默认目录本来就不该问这一步；问了就会立刻失败。
        var missing = new FakeMissingDirectoryProvider(false);
        var vm = NewViewModel(archive: service, missing: missing);

        // 走应用真实用的"自动填默认目录"入口。
        // （这里不调 LoadFilesAsync：无 Dispatcher 的测试宿主里它会碰 CollectionView 的线程限制，
        //   与本用例要验证的"显式 / 默认之分"无关。）
        vm.ArchiveFilePath = archive;
        vm.SetAutoDefaultOutputDirectory(archive);

        var expected = Path.Combine(Path.GetDirectoryName(archive)!, "包_解压后");
        Assert.Equal(expected, vm.OutputDirectory);
        Assert.False(vm.IsOutputDirectoryUserSpecified);

        var (results, _) = Capture(vm);
        await vm.ExtractHereCommand.ExecuteAsync(null);

        Assert.Empty(missing.Requests);
        Assert.Equal([expected], service.ExtractedDirectories);
        Assert.True(Directory.Exists(expected));
        Assert.Equal([ExtractionResult.Success], results);
    }

    [Fact]
    public async Task 解压_显式目录存在_不打扰用户()
    {
        var archive = WriteFile("包.zip", "archive");
        var output = Directory.CreateDirectory(Path_("已存在的目录")).FullName;
        var service = new FakeArchiveService();
        var missing = new FakeMissingDirectoryProvider(false);
        var vm = NewViewModel(archive: service, missing: missing);
        vm.ArchiveFilePath = archive;
        vm.OutputDirectory = output;
        var (results, _) = Capture(vm);

        await vm.ExtractHereCommand.ExecuteAsync(null);

        Assert.Empty(missing.Requests);
        Assert.Equal([output], service.ExtractedDirectories);
        Assert.Equal([ExtractionResult.Success], results);
    }

    // ───────────────────────── 文档转换 ─────────────────────────

    [Fact]
    public async Task 文档转换_同名输出已存在_未注册确认时默认跳过且不覆盖()
    {
        var source = WriteFile("报告.docx", "doc");
        var existing = WriteFile("报告.pdf", "old");
        var converter = new FakeDocumentConverter();
        var vm = NewViewModel(converter: converter);

        vm.AddConvertFiles([source]);
        var (results, messages) = Capture(vm);

        await vm.ConvertFilesCommand.ExecuteAsync(null);

        Assert.Empty(converter.ConvertedSources);
        Assert.Equal("old", File.ReadAllText(existing));
        Assert.True(File.Exists(source));
        Assert.Equal([ExtractionResult.Skipped], results);
        Assert.Contains("跳过", messages[0]);
    }

    [Fact]
    public async Task 文档转换_选择跳过_继续处理后续无冲突文件()
    {
        var first = WriteFile("a.docx", "a");
        WriteFile("a.pdf", "old-a");
        var second = WriteFile("b.docx", "b");

        var converter = new FakeDocumentConverter();
        var provider = new FakeConflictProvider(OutputConflictDecision.Skip);
        var vm = NewViewModel(converter: converter, conflict: provider);

        vm.AddConvertFiles([first, second]);
        var (results, _) = Capture(vm);

        await vm.ConvertFilesCommand.ExecuteAsync(null);

        Assert.Equal([second], converter.ConvertedSources);
        Assert.Equal("old-a", File.ReadAllText(Path_("a.pdf")));
        Assert.True(File.Exists(Path_("b.pdf")));
        Assert.Single(provider.Requests);
        Assert.Equal([ExtractionResult.Success], results);   // 一个成功 + 一个跳过
    }

    [Fact]
    public async Task 文档转换_选择取消_停止后续项()
    {
        var first = WriteFile("a.docx", "a");
        WriteFile("a.pdf", "old-a");
        var second = WriteFile("b.docx", "b");

        var converter = new FakeDocumentConverter();
        var provider = new FakeConflictProvider(OutputConflictDecision.Cancel);
        var vm = NewViewModel(converter: converter, conflict: provider);

        vm.AddConvertFiles([first, second]);
        var (results, messages) = Capture(vm);

        await vm.ConvertFilesCommand.ExecuteAsync(null);

        Assert.Empty(converter.ConvertedSources);
        Assert.Equal("old-a", File.ReadAllText(Path_("a.pdf")));
        Assert.False(File.Exists(Path_("b.pdf")));
        Assert.Equal([ExtractionResult.Cancelled], results);
        Assert.Contains("已取消", messages[0]);
    }

    // ───────────────────────── 图片转换 ─────────────────────────

    [Fact]
    public async Task 图片转换_同名输出已存在_未注册确认时默认跳过且不覆盖()
    {
        var source = WriteFile("照片.png", "png");
        var existing = WriteFile("照片.jpg", "old");

        var image = new FakeImageConverter();
        var vm = NewViewModel(image: image);
        vm.SelectedImageFormat = ImageTargetFormat.Jpeg;
        vm.AddImageFiles([source]);
        var (results, _) = Capture(vm);

        await vm.ConvertImagesCommand.ExecuteAsync(null);

        Assert.Empty(image.ConvertedSources);
        Assert.Equal("old", File.ReadAllText(existing));
        Assert.True(File.Exists(source));
        Assert.Equal([ExtractionResult.Skipped], results);
    }

    [Fact]
    public async Task 图片转换_选择替换_才真正覆盖()
    {
        var source = WriteFile("照片.png", "png");
        var existing = WriteFile("照片.jpg", "old");

        var image = new FakeImageConverter();
        var provider = new FakeConflictProvider(OutputConflictDecision.Replace);
        var vm = NewViewModel(image: image, conflict: provider);
        vm.SelectedImageFormat = ImageTargetFormat.Jpeg;
        vm.AddImageFiles([source]);
        var (results, _) = Capture(vm);

        await vm.ConvertImagesCommand.ExecuteAsync(null);

        Assert.Equal([source], image.ConvertedSources);
        Assert.NotEqual("old", File.ReadAllText(existing));
        Assert.Equal([ExtractionResult.Success], results);
    }

    [Fact]
    public async Task 图片转换_多张合并PDF_目标已存在_选择取消时不写入()
    {
        var first = WriteFile("一.png", "1");
        var second = WriteFile("二.png", "2");
        var existing = WriteFile("一_合并.pdf", "old");

        var image = new FakeImageConverter();
        var provider = new FakeConflictProvider(OutputConflictDecision.Cancel);
        var vm = NewViewModel(image: image, conflict: provider);
        vm.SelectedImageFormat = ImageTargetFormat.Pdf;
        vm.AddImageFiles([first, second]);
        var (results, _) = Capture(vm);

        await vm.ConvertImagesCommand.ExecuteAsync(null);

        Assert.Empty(image.ConvertedSources);
        Assert.Equal("old", File.ReadAllText(existing));
        Assert.Equal([ExtractionResult.Cancelled], results);
    }
}
