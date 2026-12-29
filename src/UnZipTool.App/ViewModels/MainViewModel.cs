using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UnZipTool.App.Models;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.App.ViewModels;

/// <summary>一次解压操作的结果，供视图决定弹窗样式。</summary>
public enum ExtractionResult
{
    /// <summary>解压成功。</summary>
    Success,

    /// <summary>解压失败（异常 / 格式错误 / 文件损坏等）。</summary>
    Failed,

    /// <summary>用户主动取消。</summary>
    Cancelled,

    /// <summary>
    /// 目标已有同名内容，按用户选择**跳过**（没有写入任何文件）。
    ///
    /// 与 <see cref="Cancelled"/> 区分开：取消是"整个操作不做了"，
    /// 跳过是"这一项不动、其余项照常"。提示语气也应该不同。
    /// </summary>
    Skipped,

}

/// <summary>解压完成事件参数。</summary>
/// <param name="Result">结果类型（成功 / 失败 / 取消）。</param>
/// <param name="Message">给用户看的提示文本。</param>
public sealed record ExtractionCompletedEventArgs(ExtractionResult Result, string Message);

/// <summary>
/// 本次运行里一次**成功解压**的记录。
///
/// 智能整理需要它来做两件事：
/// · 确定"要整理哪个目录"；
/// · 判断该目录是否**由本次解压新建**（<see cref="DestinationWasCreated"/>）——
///   只有新建的目录才能保证里面的文件都是这次解出来的。复用一个旧目录时
///   里面可能还躺着上次的文件，那就只能预览、不能移动。
/// </summary>
/// <param name="ArchivePath">压缩包路径。</param>
/// <param name="DestinationRoot">解压到的目录。</param>
/// <param name="DestinationWasCreated">解压前该目录是否不存在（即本次新建）。</param>
/// <param name="CompletedAtUtc">完成时间（UTC）。</param>
public sealed record ExtractionSession(
    string ArchivePath,
    string DestinationRoot,
    bool DestinationWasCreated,
    DateTimeOffset CompletedAtUtc);

/// <summary>
/// 主窗口视图模型：文件选择、条目列表、解压流程、进度。
///
/// 分层约定：

/// · 对话框、弹窗、文件选择等纯视图行为通过 <see cref="ExtractionCompleted"/>
///   事件与 code-behind 协作；

/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly IArchiveService _archiveService;

    // The approval is captured before the prompt and retained through every
    // password retry. Only inspect archive targets, never the user's entire tree.
    private async Task<IArchiveService> PrepareExtractionAsync(
        string archive, string destination, bool replace,
        IReadOnlyCollection<ArchiveEntryInfo>? entries = null)
    {
        if (_archiveService is not UnZipTool.Core.Services.ArchiveService) return _archiveService;
        if (!replace) return new ArchiveService(overwriteExisting: false, requireAllSelected: true);

        using var busy = IsBusy ? null : EnterBusy();
        var password = _passwordCache.Get(archive);
        var token = _cts?.Token ?? CancellationToken.None;
        try
        {
            var approval = await Task.Run(() =>
            {
                var current = entries ?? _archiveService.OpenArchive(archive, password);
                return OutputApproval.ForExtraction(destination, current.Select(e => e.FileName), token);
            }, token);
            return new ArchiveService(overwriteExisting: true, requireAllSelected: true, approved: approval);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArchiveServiceException or OperationCanceledException or ArgumentException or NotSupportedException)
        {
            // Opening a password-protected archive or inspecting a path can fail.
            // The normal operation will prompt or report the error, without
            // authorizing a single replacement from an incomplete inspection.
            return new ArchiveService(overwriteExisting: false, requireAllSelected: true);
        }
    }

    private readonly ArchivePasswordCache _passwordCache = new();
    private CancellationTokenSource? _cts;

    /// <summary>
    /// 批量队列加载 / 扫描的串行闸门。
    ///
    /// 「浏览 / 打开 / 拖放追加」都会读队列并写状态；并发进入时两次扫描会互相
    /// 覆写状态、甚至出现重复行（快速连拖两次就能复现），所以统一在这里排队。
    /// </summary>
    private readonly SemaphoreSlim _batchLoadGate = new(1, 1);

    /// <summary>批量组织入口是否可用：批量模式且当前不忙（供视图禁用按钮）。</summary>
    public bool CanBatchOrganize => IsBatchMode && !IsBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExtractHereCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExtractToDesktopCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearArchivesCommand))]
    [NotifyPropertyChangedFor(nameof(CanClearArchives))]
    [NotifyCanExecuteChangedFor(nameof(CheckArchiveCommand))]
    [NotifyPropertyChangedFor(nameof(ArchiveVolumeSummary))]
    private string? _archiveFilePath;

    /// <summary>解压输出目录（默认：压缩包同目录下的 “文件名_解压后”）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExtractHereCommand))]
    private string? _outputDirectory;

    /// <summary>
    /// 当前 <see cref="OutputDirectory"/> 是不是"打开压缩包时应用自动填的默认目录"。
    ///
    /// 只用于把**用户显式输入 / 选择**的目录与默认输出区分开
    /// （见 <see cref="ConfirmOutputDirectoryAsync"/>）：默认目录不存在时仍按既有逻辑自动创建；
    /// 用户显式给出的目录不存在时，先在操作前提醒"未找到对应文件夹"。
    /// </summary>
    private bool _outputDirectoryIsAutoDefault;

    /// <summary>
    /// 任何"不是应用自己填默认值"的赋值都算用户显式指定
    /// （在输入框里键入、点「…」选择、或测试直接赋值）。
    /// </summary>
    partial void OnOutputDirectoryChanged(string? value) => _outputDirectoryIsAutoDefault = false;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExtractHereCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExtractToDesktopCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearArchivesCommand))]
    [NotifyPropertyChangedFor(nameof(CanSmartOrganize))]
    [NotifyPropertyChangedFor(nameof(CanOpenAssistant))]
    [NotifyCanExecuteChangedFor(nameof(CheckArchiveCommand))]
    private bool _isBusy;

    /// <summary>
    /// 置忙的嵌套层数。重试流程要"扫描 → 解压"全程保持忙碌，
    /// 而共享的解压核心自己也会置忙 / 解除；用计数保证只有最外层退出时才真的解除，
    /// 否则内层解除会让扫描与解压之间的空档放开忙碌（期间可被再次触发）。
    /// </summary>
    private int _busyDepth;

    /// <summary>进入一段忙碌区间，返回释放句柄（配 using）。</summary>
    private IDisposable EnterBusy()
    {
        _busyDepth++;
        IsBusy = true;
        return new BusyScope(this);
    }

    private sealed class BusyScope(MainViewModel owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            owner._busyDepth = Math.Max(0, owner._busyDepth - 1);

            if (owner._busyDepth == 0)
            {
                owner.IsBusy = false;
            }
        }
    }

    /// <summary>
    /// 忙碌状态变化时把"看 IsBusy 的派生属性"一并通知。
    ///
    /// <see cref="CanSmartOrganize"/> 由特性声明转发，这里补充
    /// <see cref="CanBatchOrganize"/>（批量表格标题栏的文件助手按钮据此禁用）。
    /// </summary>
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanBatchOrganize));
        OnPropertyChanged(nameof(CanClearArchives));
        ClearArchivesCommand.NotifyCanExecuteChanged();
        RetryBatchArchiveCommand.NotifyCanExecuteChanged();

        // 队列调序 / 改输出目录都以"不忙"为前提，忙碌状态一变就要刷新它们
        NotifyBatchQueueState();
        NotifyWorkbenchState(rebuild: !value);
        NotifyProcessing();
    }

    [ObservableProperty]
    private double _progressValue;

    /// <summary>百分比文字（与进度条同步，如 "42%"）。</summary>
    [ObservableProperty]
    private string _progressText = "0%";

    /// <summary>解压模式的默认状态提示。</summary>
    private const string ExtractIdleHint = "就绪";

    /// <summary>图片转换模式的默认状态提示。</summary>
    private const string ImageIdleHint = "点「添加图片」选择要转换的图片；支持 PNG / JPG / BMP / GIF / TIFF，无需安装任何额外软件。";

    /// <summary>转换模式的默认状态提示。</summary>
    private const string ConvertIdleHint = "点「添加文件」选择文档，再选择目标格式。";

    /// <summary>压缩模式的默认状态提示。</summary>
    private const string CreateIdleHint = "点「添加文件 / 添加文件夹」选择要压缩的内容，或直接把文件拖到窗口里。";

    [ObservableProperty]
    private string _statusText = ExtractIdleHint;

    /// <summary>压缩包内文件条目列表，供 DataGrid 绑定（支持多选浏览）。</summary>
    public ObservableCollection<ArchiveEntryInfo> Entries { get; } = [];

    /// <summary>
    /// 条目汇总文案（"共 N 项 · 合计 X MB"），显示在文件表标题右侧。
    /// </summary>
    public string EntriesSummary
    {
        get
        {
            if (Entries.Count == 0)
            {
                return string.Empty;
            }

            var size = FormatSize(Entries.Sum(static entry => entry.Size));

            // 筛选时把"筛出多少 / 总共多少"都说清楚，
            // 否则用户会以为包里就只有这几项
            return IsSearching
                ? Localization.T($"筛选出 {VisibleEntryCount} / 共 {Entries.Count} 项")
                : Localization.T($"共 {Entries.Count} 项 · 合计 {size}");
        }
    }

    /// <summary>是否已成功载入压缩包条目（供视图切换引导态 / 紧凑态）。</summary>
    public bool HasEntries => Entries.Count > 0;

    // ─────────────────────────────────────────────────────────────
    // 智能整理：本次解压会话
    // ─────────────────────────────────────────────────────────────

    /// <summary>最近一次成功解压的记录；没有则为 null（此时智能整理只能预览）。</summary>
    public ExtractionSession? LastExtraction { get; private set; }

    /// <summary>
    /// 智能整理入口是否可用：单包模式、已载入条目、且当前不忙。
    ///
    /// 注意它**不代表"可以移动文件"** —— 那要等预览窗口里算出计划才知道。
    /// 入口始终可用（哪怕还没解压）：预览本身就是有价值的功能。
    /// </summary>
    public bool CanSmartOrganize => HasEntries && !IsBatchMode && !IsBusy;
    public bool CanOpenAssistant => CanSmartOrganize || CanBatchOrganize;

    /// <summary>
    /// 作废本次解压会话。
    ///
    /// 在"整理已经移动过文件"之后调用：目录结构变了，
    /// 原来的会话（以及基于它的移动许可）就不再成立，避免被重复整理。
    /// </summary>
    public void InvalidateExtractionSession() => LastExtraction = null;

    // ─────────────────────────────────────────────────────────────
    // 包内搜索：按文件名筛选列表
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 条目列表的筛选视图（DataGrid 绑定这个，而不是 <see cref="Entries"/>）。
    ///
    /// 用 <see cref="ICollectionView"/> 而不是另建一个"筛选结果集合"：
    /// 后者要在两处同步数据（增删改都得管），而 CollectionView 直接套在
    /// 原集合上做过滤，不存在数据不一致的可能。
    /// </summary>
    public ICollectionView EntriesView { get; }

    /// <summary>搜索关键字；为空表示不过滤。</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    partial void OnSearchTextChanged(string value)
    {
        EntriesView.Refresh();

        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(EntriesSummary));
        OnPropertyChanged(nameof(VisibleEntryCount));
    }

    /// <summary>是否正在筛选（界面据此显示结果计数）。</summary>
    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    // ─────────────────────────────────────────────────────────────
    // 列表选中状态（供「仅解压选中」按钮使用）
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 当前选中的条目数。
    ///
    /// 由视图在 SelectionChanged 里写回来 —— "哪些行被选中"是 DataGrid 的状态，
    /// ViewModel 拿不到。这里是**只写**的镜像，用于驱动按钮的显示与文案。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(SelectionButtonText))]
    private int _selectionCount;

    /// <summary>是否有选中项（决定「仅解压选中」按钮是否出现）。</summary>
    public bool HasSelection => SelectionCount > 0;

    /// <summary>按钮文案带上数量，用户不用去数选了几个。</summary>
    public string SelectionButtonText => SelectionCount > 0
        ? Localization.T($"仅解压选中（{SelectionCount}）")
        : "仅解压选中";

    /// <summary>当前筛选后可见的条目数。</summary>
    public int VisibleEntryCount => EntriesView.Cast<object>().Count();

    /// <summary>
    /// 当前包内是否含加密条目。
    ///
    /// zip 的中央目录不加密，所以加密包也能列出条目 —— 界面据此**提前**提示
    /// "解压时需要密码"，而不是等用户点了按钮才弹框。
    /// </summary>
    public bool HasEncryptedEntries => Entries.Any(static e => e.IsEncrypted);

    /// <summary>加密提示文案；未加密时为空字符串（配合 EmptyToVisibility 隐藏）。</summary>
    public string EncryptionHint => HasEncryptedEntries ? "🔒 含加密文件，解压时需要密码" : string.Empty;

    // ─────────────────────────────────────────────────────────────
    // 批量解压：一次选多个压缩包，各自解到「包名_解压后」
    // ─────────────────────────────────────────────────────────────

    /// <summary>批量解压队列。非空即处于批量模式（此时 <see cref="Entries"/> 为空）。</summary>
    public ObservableCollection<BatchArchiveItem> BatchItems { get; } = [];

    /// <summary>是否处于批量模式（选了 2 个及以上压缩包）。</summary>
    public bool IsBatchMode => BatchItems.Count > 0;

    // 内容区三选一：条目表 / 批量队列 / 空状态。
    //
    // 用 VM 上的派生属性而不是 XAML 里的 MultiBinding：
    // 组合条件写在 XAML 里既难读也测不到，放在这里可以随 ViewModel 一起被单元测试覆盖。
    /// <summary>显示包内条目表（单包模式且已载入）。</summary>
    public bool ShowEntryTable => !IsBatchMode;

    /// <summary>显示批量队列。</summary>
    public bool ShowBatchList => IsBatchMode;

    /// <summary>显示"还没有打开压缩包"引导态。</summary>
    public bool ShowEmptyState => !HasEntries && !IsBatchMode;

    /// <summary>
    /// 解压操作行是否可用：单包已载入，或批量队列非空。
    /// </summary>
    public bool HasWorkToDo => HasEntries || IsBatchMode;

    /// <summary>批量队列汇总文案，显示在列表标题右侧。</summary>
    public string BatchSummary
    {
        get
        {
            if (BatchItems.Count == 0)
            {
                return string.Empty;
            }

            var totalFiles = BatchItems.Sum(static i => i.EntryCount);
            var totalBytes = BatchItems.Sum(static i => i.TotalSize);
            return Localization.T($"{BatchItems.Count} 个压缩包 · {totalFiles} 个文件 · 合计 {FormatSize(totalBytes)}");
        }
    }

    /// <summary>
    /// 把某一项从待解压队列里移出（**只动列表，不碰磁盘**）。
    ///
    /// ## 为什么做成一个公共方法
    ///
    /// 标题行的「移出列表」按钮、队列表格的右键菜单、表格上的 Delete 键三个入口
    /// 都调它 —— "忙时拒绝"和"是不是当前成员"这两条判定只能有一处，
    /// 否则三个入口迟早会不一致（有的能点、有的不能）。
    ///
    /// ## 判定与后果
    ///
    /// · <see cref="IsBusy"/> 时拒绝：扫描 / 解压中改动集合会与正在跑的循环打架；
    /// · 不在 <see cref="BatchItems"/> 里的对象拒绝：右键菜单或按钮可能拿着上一轮的引用；
    /// · 其余项**原对象、原状态**保留，不重建列表，也不改它们的进度 / 结果；
    /// · 移出最后一项后队列为空，界面回到空状态，并显式清掉
    ///   <see cref="ArchiveFilePath"/> 与 <see cref="LastExtraction"/>，
    ///   不让上一个包的路径或解压会话残留到下一次操作；
    /// · 集合变化的派生属性由构造函数里挂的 <c>BatchItems.CollectionChanged</c>
    ///   统一转发，这里不重复通知；
    /// · **不调用任何删除文件的 API** —— 原压缩包留在磁盘原位置。
    /// </summary>
    /// <param name="item">要移出的队列项。</param>
    /// <returns>真的移出了返回 <see langword="true"/>；被拒绝（忙碌 / 非当前成员）返回 <see langword="false"/>。</returns>
    public bool RemoveBatchArchive(BatchArchiveItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (IsBusy)
        {
            StatusText = "正在读取或解压，暂时不能移出列表。";
            return false;
        }

        if (!BatchItems.Contains(item))
        {
            return false;
        }

        // 触发 CollectionChanged → 构造函数里挂的处理器刷新全部派生属性与命令可用性
        _passwordCache.Forget(item.FilePath);
        BatchItems.Remove(item);

        // 批量模式下这两个本来就该是空的；这里显式清一次，保证"队列已空"之后
        // 不会残留上一个包的路径 / 解压会话（否则智能整理可能对着旧目录给建议）。
        ArchiveFilePath = null;
        LastExtraction = null;

        StatusText = BatchItems.Count == 0
            ? Localization.T($"已把「{item.FileName}」移出列表，队列已空；原压缩包保留在磁盘原位置，未删除。")
            : Localization.T($"已把「{item.FileName}」移出列表；原压缩包保留在磁盘原位置，未删除。");

        return true;
    }

    /// <summary>
    /// 解压模式是否有"可清空的选择"：路径框里有内容，或队列 / 条目列表非空。
    /// </summary>
    public bool CanClearArchives
        => !IsBusy
           && (!string.IsNullOrWhiteSpace(ArchiveFilePath)
               || BatchItems.Count > 0
               || Entries.Count > 0);

    /// <summary>
    /// 一键回到"什么都没选"的状态（解压模式的清空按钮）。
    ///
    /// 清掉的是**选择**：路径框、批量队列、单包条目列表、搜索词、目标目录、
    /// 上一次解压会话与进度；**不删除任何文件**，原压缩包留在磁盘原位置。
    ///
    /// 忙碌时拒绝（扫描 / 解压中改动集合会与正在跑的循环打架）。
    /// </summary>
    /// <returns>真的清空了返回 <see langword="true"/>；忙碌时拒绝返回 <see langword="false"/>。</returns>
    public bool ClearArchiveSelection()
    {
        if (IsBusy)
        {
            StatusText = "正在读取或解压，暂时不能清空选择。";
            return false;
        }

        var hadSelection = CanClearArchives;
        _passwordCache.Clear();

        // 先清集合再清路径：集合变化会刷新 IsBatchMode / ShowEntryTable 等派生状态
        ClearBatch();
        ClearEntries();

        // "选中了哪些条目"是 DataGrid 的状态，这里把镜像计数归零，按钮随之消失
        SelectionCount = 0;

        ArchiveFilePath = null;
        OutputDirectory = null;
        SearchText = string.Empty;
        LastExtraction = null;
        ProgressValue = 0;
        ProgressText = "0%";

        OnPropertyChanged(nameof(IsBatchMode));
        OnPropertyChanged(nameof(ShowEntryTable));
        OnPropertyChanged(nameof(ShowBatchList));
        OnPropertyChanged(nameof(ShowEmptyState));

        StatusText = hadSelection
            ? "已清空选择；原压缩包保留在磁盘原位置，未删除。"
            : "当前没有可清空的选择。";

        ClearArchivesCommand.NotifyCanExecuteChanged();
        return true;
    }

    /// <summary>「清空选择」命令。</summary>
    [RelayCommand(CanExecute = nameof(CanClearArchives))]
    private void ClearArchives() => ClearArchiveSelection();

    /// <summary>
    /// 重试批量队列里**失败的那一项**（只动这一项）。
    ///
    /// 重新扫描、检查密码及输出冲突，再用共享的解压逻辑单独解压它。
    ///
    /// 忙碌 / 非当前成员 / 非 Failed 一律直接返回，其余项的对象与状态一概不动；
    /// 全程保持忙碌（含扫描与解压这段），取消后队列仍可继续处理。
    /// </summary>
    /// <param name="item">要重试的队列项。</param>
    /// <returns>真的执行了重试返回 <see langword="true"/>；被拒绝返回 <see langword="false"/>。</returns>
    public async Task<bool> RetryBatchArchiveAsync(BatchArchiveItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (IsBusy || !BatchItems.Contains(item) || item.State != BatchItemState.Failed)
        {
            return false;
        }

        // 扫描与解压判定都在这段忙碌区间内，中途不放开
        using (EnterBusy())
        {
            item.State = BatchItemState.Scanning;
            item.Detail = "正在重新读取…";
            StatusText = Localization.T($"正在重试「{item.FileName}」：重新读取内容…");

            try
            {
                IReadOnlyList<ArchiveEntryInfo> entries = [];

                // 与首次扫描一致：加密包先弹密码框；用户取消则保持失败，不抽空其它队列
                var opened = await RunWithPasswordAsync(item.FilePath, async password =>
                    entries = await Task.Run(() => _archiveService.OpenArchive(item.FilePath, password)));

                if (!opened)
                {
                    item.State = BatchItemState.Failed;
                    item.Detail = "需要密码（已取消）";
                    StatusText = Localization.T($"已取消重试「{item.FileName}」（需要密码）。");
                    return false;
                }

                item.EntryCount = entries.Count;
                item.TotalSize = entries.Sum(static e => e.Size);
                item.State = BatchItemState.Ready;
                item.Detail = "待解压";
                OnPropertyChanged(nameof(BatchSummary));

                // 默认目标与首次解压一致（包旁边）；已成功解过才用上次的真实目录
                var destination = string.IsNullOrWhiteSpace(item.LastOutputDirectory)
                    ? item.OutputDirectory
                    : item.LastOutputDirectory!;

                // 这一项重试同样进入统一处理记录（会开启一次只含这一项的新会话）
                await StartBatchExtractAsync(
                    [item], baseDirectory: null, exactDestination: destination);
                return true;
            }
            catch (ArchiveServiceException ex)
            {
                item.State = BatchItemState.Failed;
                item.Detail = ex.Message;
                StatusText = Localization.T($"重试失败：{ex.Message}");
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or NotSupportedException or ArgumentException or PathTooLongException)
            {
                item.State = BatchItemState.Failed;
                item.Detail = ex.Message;
                StatusText = Localization.T($"重试失败：{ex.Message}");
                return false;
            }
        }
    }

    private bool CanRetryBatchArchive(BatchArchiveItem? item)
        => !IsBusy
           && item is { State: BatchItemState.Failed }
           && BatchItems.Contains(item);

    /// <summary>「重试这一项」命令（操作列 / 右键菜单）。</summary>
    [RelayCommand(CanExecute = nameof(CanRetryBatchArchive))]
    private Task RetryBatchArchive(BatchArchiveItem? item)
        => item is null ? Task.CompletedTask : RetryBatchArchiveAsync(item);

    /// <summary>解压结束时触发（成功 / 失败 / 取消），由视图订阅并弹窗提示。</summary>
    public event EventHandler<ExtractionCompletedEventArgs>? ExtractionCompleted;

    /// <summary>构造函数。</summary>
    /// <param name="archiveService">解压服务（可注入以便测试）。</param>
    /// <param name="createService">压缩服务（可注入以便测试）。</param>
    /// <param name="converter">文档转换服务（可注入以便测试）。</param>
    /// <param name="imageConverter">图片转换服务（可注入以便测试）。</param>
    public MainViewModel(IArchiveService? archiveService = null,
        IArchiveCreateService? createService = null, IDocumentConverter? converter = null,
        IImageConverter? imageConverter = null)
    {
        _archiveService = archiveService ?? new ArchiveService();
        _creator = createService ?? new ArchiveCreateService();
        _converter = converter ?? new DocumentConverter();
        _imageConverter = imageConverter ?? new ImageConverter();

        StatusText = IdleHintFor(WorkOperation.Extract);

        // 条目列表的筛选视图：DataGrid 绑定这个，搜索框改 SearchText 即可过滤。
        // 用 CollectionView 而不是另建"筛选结果集合"，避免两处数据同步。
        EntriesView = CollectionViewSource.GetDefaultView(Entries);
        EntriesView.Filter = MatchesSearch;

        // 列表变化 → 刷新派生属性（ObservableCollection 不参与属性通知，必须手动转发）
        Entries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(EntriesSummary));
            OnPropertyChanged(nameof(HasEntries));
            OnPropertyChanged(nameof(HasEncryptedEntries));
            OnPropertyChanged(nameof(EncryptionHint));
            OnPropertyChanged(nameof(HasWorkToDo));
            OnPropertyChanged(nameof(ShowEntryTable));
            OnPropertyChanged(nameof(ShowEmptyState));
            OnPropertyChanged(nameof(VisibleEntryCount));
            OnPropertyChanged(nameof(CanSmartOrganize));
            OnPropertyChanged(nameof(CanOpenAssistant));
            OnPropertyChanged(nameof(CanClearArchives));
            ClearArchivesCommand.NotifyCanExecuteChanged();
        };

        // 批量队列同理；IsBatchMode 变化还要刷新解压按钮的可用性
        BatchItems.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(BatchSummary));
            OnPropertyChanged(nameof(IsBatchMode));
            OnPropertyChanged(nameof(HasWorkToDo));
            OnPropertyChanged(nameof(ShowEntryTable));
            OnPropertyChanged(nameof(ShowBatchList));
            OnPropertyChanged(nameof(ShowEmptyState));
            OnPropertyChanged(nameof(CanSmartOrganize));
            OnPropertyChanged(nameof(CanOpenAssistant));
            OnPropertyChanged(nameof(CanBatchOrganize));

            ExtractHereCommand.NotifyCanExecuteChanged();
            ExtractToDesktopCommand.NotifyCanExecuteChanged();
            OpenCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanClearArchives));
            ClearArchivesCommand.NotifyCanExecuteChanged();
            RetryBatchArchiveCommand.NotifyCanExecuteChanged();

            // 增删 / 调序都会改变"能不能再上移 / 下移"，调序命令的可用性统一在这里刷新
            NotifyBatchQueueState();
        };

    }

    public IArchiveService ArchiveService => _archiveService;
    public IArchiveCreateService ArchiveCreateService => _creator;
    public IDocumentConverter DocumentConverter => _converter;
    public IImageConverter ImageConverter => _imageConverter;

    /// <summary>
    /// 密码索取入口，由视图注入（见 <see cref="IArchivePasswordProvider"/>）。
    ///
    /// 为 <see langword="null"/> 时遇到加密包直接按失败处理 ——
    /// 这样 ViewModel 在没有视图的环境（比如单元测试）里也能正常工作。
    /// </summary>
    public IArchivePasswordProvider? PasswordProvider { get; set; }

    /// <summary>
    /// 压缩密码的重新确认入口，由视图注入（见 <see cref="ICompressionPasswordProvider"/>）。
    ///
    /// 只在**重试加密压缩**时用到：加密压缩的密码不保存，重试必须先向用户重新确认。
    /// 为 <see langword="null"/> 时（单元测试 / 无界面宿主）重试会被中止并说明原因，
    /// 绝不会拿一个空密码偷偷产出未加密的压缩包。
    /// </summary>
    public ICompressionPasswordProvider? CompressionPasswordProvider { get; set; }

    /// <summary>
    /// 输出同名冲突的确认入口，由视图注入（见 <see cref="IOutputConflictProvider"/>）。
    ///
    /// 为 <see langword="null"/> 时（单元测试 / 无界面宿主）**默认不覆盖**：
    /// 冲突一律按 <see cref="OutputConflictDecision.Skip"/> 处理。
    /// 这样 ViewModel 在没有视图的环境里也不会静默覆盖用户文件。
    /// </summary>
    public IOutputConflictProvider? OutputConflictProvider { get; set; }

    /// <summary>
    /// 用户**显式输入 / 选择**的输出目录不存在时的提醒入口，由视图注入
    /// （见 <see cref="IMissingOutputDirectoryProvider"/>）。
    ///
    /// 为 <see langword="null"/> 时（单元测试 / 无界面宿主）**不拦截**：保持既有"自动创建目录"的行为，
    /// 这样无界面路径与既有测试不受影响。真实界面注册后才会在操作前提醒"未找到对应文件夹"。
    /// </summary>
    public IMissingOutputDirectoryProvider? MissingOutputDirectoryProvider { get; set; }

    /// <summary>
    /// 当前单包输出目录是不是用户显式给出的（不是应用自动填的默认「包名_解压后」）。
    /// 供测试与批量路径复用同一判定。
    /// </summary>
    internal bool IsOutputDirectoryUserSpecified
        => !_outputDirectoryIsAutoDefault && !string.IsNullOrWhiteSpace(OutputDirectory);

    /// <summary>
    /// 预检输出目录：只对**用户显式输入 / 选择**且不存在的目录提醒"未找到对应文件夹"。
    ///
    /// · 应用自动填的默认目录（<see cref="SetAutoDefaultOutputDirectory"/>）与批量项的默认目录
    ///   不经过这里，保持既有的自动创建逻辑不变；
    /// · 目录探测放在线程池上：断开的网络路径 / 掉线的盘符会让 <see cref="Directory.Exists"/>
    ///   阻塞数秒甚至更久，绝不能在 UI 线程上做（这就是"不卡主线程"的落点）。
    /// </summary>
    /// <returns><see langword="true"/> 表示可以继续；<see langword="false"/> 表示用户取消了本次操作。</returns>
    private async Task<bool> ConfirmOutputDirectoryAsync(string? directory, bool userSpecified, string operation)
    {
        if (!userSpecified || string.IsNullOrWhiteSpace(directory))
        {
            return true;
        }

        // 探测与提醒期间先占住"忙碌"：这是异步探测，期间命令若仍可点会并发进入第二次解压。
        // （模态对话框自身会跑嵌套消息循环，与 ResolveOutputConflict 同一套处理。）
        using var confirmation = IsBusy ? null : EnterBusy();

        var exists = await Task.Run(() => Directory.Exists(directory)).ConfigureAwait(true);

        if (exists)
        {
            return true;
        }

        // 没有视图可问（单元测试 / 无界面宿主）：不拦截，保持既有"自动创建"行为。
        if (MissingOutputDirectoryProvider is null)
        {
            return true;
        }

        if (MissingOutputDirectoryProvider.ConfirmCreateDirectory(directory, operation))
        {
            return true;
        }

        StatusText = Localization.T($"未找到对应文件夹：{directory}（已取消，未写入任何文件）。");
        return false;
    }

    /// <summary>
    /// 询问用户如何处置一次输出冲突；未注册提供者时返回
    /// <see cref="OutputConflictDecision.Skip"/>（默认不覆盖）。
    /// </summary>
    private OutputConflictDecision ResolveOutputConflict(
        string targetPath, OutputConflictKind kind, string operation, IReadOnlyList<string>? volumes = null)
    {
        // Modal dialogs run a nested dispatcher loop: keep commands locked during confirmation.
        using var confirmation = IsBusy ? null : EnterBusy();
        return OutputConflictProvider?.RequestDecision(
                   new OutputConflictRequest(targetPath, kind, operation) { AffectedVolumes = volumes ?? [] })
               ?? OutputConflictDecision.Skip;
    }

    internal static string? ExistingArchiveOutput(string destination, bool split, List<string>? volumes = null)
    {
        if (!split) return File.Exists(destination) ? destination : null;
        try
        {
            var fullPath = Path.GetFullPath(destination);
            var directory = Path.GetDirectoryName(fullPath)!;
            if (!Directory.Exists(directory)) return null;
            var prefix = Path.GetFileName(fullPath) + ".";
            var matches = Directory.EnumerateFiles(directory)
                .Where(path =>
                {
                    var name = Path.GetFileName(path);
                    if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
                    var suffix = name[prefix.Length..];
                    return suffix.Length >= 3 && suffix.All(char.IsAsciiDigit)
                        && int.TryParse(suffix, out var number) && number > 0;
                }).OrderBy(path => int.Parse(Path.GetFileName(path)[prefix.Length..], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            volumes?.AddRange(matches);
            return matches.FirstOrDefault();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // An unreadable destination cannot be assumed empty.
            return destination;
        }
    }

    /// <summary>
    /// 目标目录里是否已经有内容。
    ///
    /// 只做**一层**枚举（不递归），而且只针对调用方明确给出的输出目录 ——
    /// 不扫描用户目录树，也不去解析压缩包内条目（路径越界安全仍由 Core 负责）。
    /// 读不到（权限 / 设备错误）时按"有内容"处理：宁可多问一次，也不静默覆盖。
    /// </summary>
    internal static bool DirectoryHasEntries(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                   && Directory.EnumerateFileSystemEntries(directory).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// 带密码重试地执行一次压缩包操作。
    ///
    /// ## 为什么要循环
    ///
    /// 底层对「密码错误」和「没提供密码」抛的是**同一个异常**，无法预先区分。
    /// 所以流程只能是：先试（可能没密码）→ 失败就问 → 拿到再试 → 再失败就是密码不对。
    ///
    /// ## 用户取消
    ///
    /// 返回 <see langword="false"/>。调用方据此把状态置为"已取消"，
    /// 而不是"失败" —— 用户主动放弃不是错误。
    /// </summary>
    /// <remarks>
    /// 声明为 internal 而非 private：测试项目通过 InternalsVisibleTo 直接验证
    /// 重试/取消/缓存三条分支。走公开路径测需要构造完整的 WPF 环境，不划算。
    /// </remarks>
    internal async Task<bool> RunWithPasswordAsync(string archivePath, Func<string?, Task> action)
    {
        var password = _passwordCache.Get(archivePath);

        while (true)
        {
            try
            {
                await action(password);

                if (!string.IsNullOrEmpty(password))
                {
                    _passwordCache.Remember(archivePath, password);
                }

                return true;
            }
            catch (ArchiveEncryptedException)
            {
                // 上一轮是否真的用过密码 —— 决定提示措辞（见 IArchivePasswordProvider）
                _passwordCache.Forget(archivePath);
                var hadPassword = !string.IsNullOrEmpty(password);
                var entered = PasswordProvider?.RequestPassword(archivePath, hadPassword);

                if (entered is null)
                {
                    return false;
                }

                password = entered;
            }
        }
    }

    // Inline theme forms use the existing in-memory cache; passwords are never persisted
    // or echoed back to the web page. Verification and wrong-password retry stay unchanged.
    internal void RememberInlineArchivePassword(string? password)
    {
        if (!string.IsNullOrWhiteSpace(ArchiveFilePath) && !string.IsNullOrEmpty(password))
            _passwordCache.Remember(ArchiveFilePath, password);
    }

    private bool CanOpen()
        => !IsBusy && !string.IsNullOrWhiteSpace(ArchiveFilePath);

    // 批量模式下没有"当前压缩包"，可用性改由队列是否非空决定
    private bool CanExtractHere()
        => !IsBusy
           && (IsBatchMode
               || (!string.IsNullOrWhiteSpace(ArchiveFilePath)
                   && !string.IsNullOrWhiteSpace(OutputDirectory)));

    private bool CanExtractToDesktop()
        => !IsBusy && (IsBatchMode || !string.IsNullOrWhiteSpace(ArchiveFilePath));

    private bool CanCancel() => IsBusy;

    /// <summary>“打开”命令：打开当前输入框路径的压缩包。</summary>
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private Task OpenAsync()
        => LoadFileAsync(ArchiveFilePath!);

    /// <summary>“解压到此处”命令：单个包解到输出目录，批量时每个包解到各自的「包名_解压后」。</summary>
    [RelayCommand(CanExecute = nameof(CanExtractHere))]
    private Task ExtractHereAsync()
        => IsBatchMode
            ? ExtractBatchAsync(null)
            : ExtractToAsync(OutputDirectory!, IsOutputDirectoryUserSpecified);

    /// <summary>“解压到桌面”命令：解压到 桌面\压缩包名_解压后；批量时每个包一个子目录。</summary>
    [RelayCommand(CanExecute = nameof(CanExtractToDesktop))]
    private Task ExtractToDesktopAsync()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        if (IsBatchMode)
        {
            return ExtractBatchAsync(desktop);
        }

        var folderName = ArchiveInput.GetArchiveBaseName(ArchiveFilePath!) + "_解压后";

        // 桌面路径是应用推导出来的，不是用户输入的目录：不需要"未找到对应文件夹"提醒。
        return ExtractToAsync(Path.Combine(desktop, folderName), userSpecified: false);
    }

    /// <summary>“取消”命令：触发 CancellationTokenSource.Cancel() 中止解压 / 压缩。</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    /// <summary>
    /// 由视图（拖放 / 文件对话框 / “打开”命令）调用：
    /// 先自动检测格式，再读取条目填充列表。
    /// </summary>
    public async Task LoadFileAsync(string path)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        // ① 自动检测格式：扩展名不属于受支持列表时直接给出友好提示
        if (!_archiveService.IsSupportedFile(path))
        {
            StatusText = Localization.T($"不支持的格式：{Path.GetFileName(path)}（支持 zip / rar / 7z / tar / tar.gz / tar.bz2 / tar.xz）");
            return;
        }

        using var loading = EnterBusy();
        if (ArchiveFilePath is { } oldPath && !StringComparer.OrdinalIgnoreCase.Equals(oldPath, path))
            _passwordCache.Forget(oldPath);
        _openedZip = null;
        ArchiveFilePath = path;
        ProgressValue = 0;
        ProgressText = "0%";

        // 换了压缩包：上一次解压的会话不再适用
        LastExtraction = null;

        try
        {
            // 枚举条目涉及完整 IO 扫描，放后台线程避免卡 UI。
            //
            // 这里也要处理密码：zip 的中央目录不加密（能直接列），
            // 但 7z 可以用 -mhe=on 连文件名一起加密，那种包不给密码连列目录都会失败。
            IReadOnlyList<ArchiveEntryInfo> entries = [];
            OutputApproval? version = null;
            if (_archiveService is UnZipTool.Core.Services.ArchiveService && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                // A read-only location or a linked directory can still be browsed.
                // Only enable edits when we can establish a stable source version.
                try { version = await Task.Run(() => OutputApproval.Capture([path])); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            }

            var opened = await RunWithPasswordAsync(path, async password =>
                entries = await Task.Run(() => _archiveService.OpenArchive(path, password)));

            if (!opened)
            {
                ClearEntries();
                StatusText = "已取消（加密压缩包需要密码）。";
                return;
            }

            // ② 调用 OpenArchive 成功 → 显示文件列表
            if (version?.Contains(path) == true)
            {
                if (!await Task.Run(() => version.IsCurrent(path)))
                    throw new ArchiveServiceException("读取期间压缩包发生变化，请重新打开。");
                _openedZip = version;
            }

            Entries.Clear();
            foreach (var entry in entries)
            {
                Entries.Add(entry);
            }

            // 成功打开后刷新默认输出目录（用户可随时手改或用“…”重新选择）
            SetAutoDefaultOutputDirectory(path);

            var totalSize = entries.Sum(static entry => entry.Size);
            StatusText = Localization.T($"已就绪：{Path.GetFileName(path)}（共 {entries.Count} 个文件，合计 {FormatSize(totalSize)}）");
        }
        catch (Exception ex) when (ex is ArchiveServiceException or IOException or UnauthorizedAccessException)
        {
            // ③ 打开失败（不存在 / 不支持 / 损坏 / 加密等业务异常）→ 友好错误提示
            Entries.Clear();
            StatusText = Localization.T($"打开失败：{ex.Message}");
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 批量解压：一次载入多个压缩包，逐个解到「包名_解压后」
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 载入一个或多个压缩包：1 个走原来的单包模式（列出包内条目），
    /// 2 个及以上进入批量模式（改为显示压缩包队列）。
    ///
    /// 视图层（拖放 / 文件对话框）只调用这一个入口，模式分流在这里做，
    /// 避免"拖放走批量、按钮走单个"这类两处逻辑不一致的问题。
    /// </summary>
    public async Task LoadFilesAsync(IReadOnlyList<string> paths)
    {
        // 串行化：浏览 / 打开 / 拖入都可能并发进入，后到者必须等前一次读完再动队列
        await _batchLoadGate.WaitAsync();
        try
        {
            await LoadFilesCoreAsync(paths);
        }
        finally
        {
            _batchLoadGate.Release();
        }
    }

    private async Task LoadFilesCoreAsync(IReadOnlyList<string> paths)
    {
        if (IsBusy || paths is null || paths.Count == 0)
        {
            return;
        }

        // 过滤掉不支持的格式，并去掉重复项（拖放时用户可能框选到同一个文件两次）
        var supported = paths
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(_archiveService.IsSupportedFile)
            .ToArray();

        if (supported.Length == 0)
        {
            StatusText = paths.Count == 1
                ? Localization.T($"不支持的格式：{Path.GetFileName(paths[0])}（支持 zip / rar / 7z / tar / tar.gz / tar.bz2 / tar.xz）")
                : "所选文件中没有可识别的压缩包格式。";
            return;
        }

        if (supported.Length == 1)
        {
            ClearBatch();
            await LoadFileAsync(supported[0]);
            return;
        }

        await LoadBatchAsync(supported);
    }

    // ─────────────────────────────────────────────────────────────
    // 解压模式拖入 = 追加
    //
    // 与「浏览 / 打开」的区别只在**首次**：
    //   · 队列为空 + 只拖 1 个 → 走单包预览（LoadFilesAsync 的同一条路径）；
    //   · 已加载单包 + 再拖包 → 先把原包提升进队列，再追加新包（原包与状态保留）；
    //   · 已是批量 → 只扫描本次新项追加，不重建、不重置已有项。
    // 重复项 / 不支持的格式一律安静忽略，绝不清空已有队列。
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 拖放追加：把新拖入的压缩包并入当前队列。
    ///
    /// 用 <see cref="_batchLoadGate"/> 串行保护 —— 快速连拖两次若并发进入，
    /// 两次扫描会互相覆写状态、并可能出现重复行。
    /// </summary>
    public async Task AppendDroppedArchivesAsync(IReadOnlyList<string> paths)
    {
        if (paths is null || paths.Count == 0)
        {
            return;
        }

        await _batchLoadGate.WaitAsync();
        try
        {
            // 规范化 + 过滤 + 去重都放在这里：拖入的路径可能带相对段或大小写差异
            var candidates = NormalizeArchivePaths(paths);
            if (candidates.Count == 0)
            {
                if (!IsBatchMode)
                {
                    StatusText = Localization.T(
                        $"不支持的格式：{Path.GetFileName(paths[0])}（支持 zip / rar / 7z / tar / tar.gz / tar.bz2 / tar.xz）");
                }

                return;
            }

            if (IsBusy)
            {
                return;
            }

            if (!IsBatchMode)
            {
                // 首次且只有一个包：保持单包预览（不因为换成拖入而改变首次体验）
                if (candidates.Count == 1 && string.IsNullOrWhiteSpace(ArchiveFilePath))
                {
                    await LoadFilesCoreAsync(candidates);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(ArchiveFilePath) &&
                    candidates.All(path => string.Equals(path, Path.GetFullPath(ArchiveFilePath), StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                // 已加载单包 → 提升为批量，原包保留在队列首位
                PromoteSingleArchiveToBatch();

                if (!IsBatchMode)
                {
                    await LoadBatchAsync(candidates);
                    return;
                }
            }

            var pendingItems = BatchItems.Where(item => item.State == BatchItemState.Pending).ToArray();
            if (pendingItems.Length > 0)
            {
                await ScanBatchItemsAsync(pendingItems, true);
            }
            await AppendBatchAsync(candidates);
        }
        finally
        {
            _batchLoadGate.Release();
        }
    }

    /// <summary>
    /// 规范化 + 过滤支持格式 + 大小写无关去重。
    ///
    /// <see cref="Path.GetFullPath(string)"/> 是为了让 <c>a.zip</c> 与
    /// <c>.\a.zip</c>、以及不同大小写写法的同一路径只算一次。
    /// 路径非法时跳过该项，不让它把整次拖入打断。
    /// </summary>
    private List<string> NormalizeArchivePaths(IReadOnlyList<string> paths)
    {
        var result = new List<string>(paths.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            full = ArchiveInput.GetFirstVolumePath(full);
            if (!_archiveService.IsSupportedFile(full) || !seen.Add(full))
            {
                continue;
            }

            result.Add(full);
        }

        return result;
    }

    /// <summary>
    /// 把当前单包提升为批量队列的第一项（没有已加载的单包时不动）。
    /// </summary>
    private void PromoteSingleArchiveToBatch()
    {
        if (string.IsNullOrWhiteSpace(ArchiveFilePath) || IsBatchMode)
        {
            return;
        }

        var original = Path.GetFullPath(ArchiveFilePath);
        var originalItem = new BatchArchiveItem(original)
        {
            EntryCount = Entries.Count,
            TotalSize = Entries.Sum(static entry => entry.Size),
            State = HasEntries ? BatchItemState.Ready : BatchItemState.Pending,
            Detail = HasEntries ? "待解压" : "等待检查"
        };

        // 顺序要紧：先清空条目，否则 ShowEntryTable / ShowBatchList 会同时为真
        ClearEntries();
        ClearBatch();
        BatchItems.Add(originalItem);

        ArchiveFilePath = null;
        LastExtraction = null;
        OnPropertyChanged(nameof(IsBatchMode));
    }

    /// <summary>
    /// 进入批量模式：为每个包建一项并**逐个读出条目数与体积**。
    ///
    /// 读取放在后台线程；损坏或加密的包在这里就被标记为失败，
    /// 用户能在按下解压之前就看到哪几个包有问题。
    /// </summary>
    /// <param name="paths">要处理的压缩包路径。</param>
    /// <param name="append">
    /// <see langword="true"/> 表示追加：只把 <paramref name="paths"/> 建成新项并扫描，
    /// 已有项及其状态一概不动。默认 <see langword="false"/>（替换整个队列）。
    /// </param>
    private async Task LoadBatchAsync(IReadOnlyList<string> paths, bool append = false)
    {
        var newItems = new List<BatchArchiveItem>(paths.Count);

        if (!append)
        {
            ClearEntries();
            ClearBatch();
        }

        foreach (var path in paths)
        {
            var item = new BatchArchiveItem(path);
            BatchItems.Add(item);
            newItems.Add(item);
        }

        if (newItems.Count == 0)
        {
            return;
        }

        if (!append)
        {
            // 批量模式下没有"当前压缩包"，输入框文案改为说明当前状态
            ArchiveFilePath = null;
            LastExtraction = null;
        }

        OnPropertyChanged(nameof(IsBatchMode));

        await ScanBatchItemsAsync(newItems, append);
    }

    /// <summary>
    /// 扫描一批（**本次新增的**）队列项：读出条目数 / 体积，或标记失败。
    ///
    /// 只接受调用方给的那一份列表，不在这里遍历 <see cref="BatchItems"/> ——
    /// 追加时重新扫描全部项会把已解压完成的项状态重置回「待解压」。
    /// </summary>
    private async Task ScanBatchItemsAsync(IReadOnlyList<BatchArchiveItem> newItems, bool append)
    {
        var scanningText = append
            ? Localization.T($"已追加 {newItems.Count} 个压缩包，正在读取内容…")
            : Localization.T($"已选择 {newItems.Count} 个压缩包，正在读取内容…");

        // 扫描期间置忙：拖放判定与各模式按钮都据此禁用，避免读一半又被拖入
        IsBusy = true;
        StatusText = scanningText;

        try
        {
            foreach (var item in newItems)
            {
                item.State = BatchItemState.Scanning;

                try
                {
                    var entries = await Task.Run(() => _archiveService.OpenArchive(item.FilePath));
                    item.EntryCount = entries.Count;
                    item.TotalSize = entries.Sum(static e => e.Size);
                    item.State = BatchItemState.Ready;
                    item.Detail = "待解压";
                }
                catch (ArchiveServiceException ex)
                {
                    // 单个包失败不影响其它包 —— 这正是批量模式该有的行为
                    item.State = BatchItemState.Failed;
                    item.Detail = ex.Message;
                }
                catch (Exception ex)
                {
                    item.State = BatchItemState.Failed;
                    item.Detail = ex.Message;
                }

                OnPropertyChanged(nameof(BatchSummary));
            }

            var ready = newItems.Count(static i => i.State is BatchItemState.Ready or BatchItemState.Cancelled);
            var failed = newItems.Count(static i => i.State == BatchItemState.Failed);

            StatusText = failed == 0
                ? Localization.T($"已就绪：{ready} 个压缩包（{BatchSummary}）")
                : Localization.T($"已就绪：{ready} 个可解压，{failed} 个有问题（见列表标注）");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 追加拖入的压缩包：跳过已入队的路径，只扫描本次真正新增的项。
    ///
    /// 全部重复 / 全部不支持时**不清空队列**，也不改状态栏 ——
    /// 用户重复拖同一个包不该看起来像"操作生效了"。
    /// </summary>
    private async Task AppendBatchAsync(IReadOnlyList<string> paths)
    {
        var existing = new HashSet<string>(
            BatchItems.Select(static i => i.FilePath),
            StringComparer.OrdinalIgnoreCase);

        var newPaths = paths.Where(existing.Add).ToArray();

        if (newPaths.Length == 0)
        {
            return;
        }

        await LoadBatchAsync(newPaths, append: true);
    }

    /// <summary>
    /// 为批量模式下的文件助手**只读**打开选中的那个压缩包，返回条目给助手窗口预览。
    ///
    /// ## 为什么单独开一个入口
    ///
    /// 批量模式下 <see cref="Entries"/> 是空的（界面显示的是队列），但助手要分析包内条目。
    /// 直接调 <see cref="LoadFileAsync"/> 会把队列整个替换成单包预览 —— 用户只是想看一眼建议，
    /// 不该因此丢掉已经排好的整批任务。
    ///
    /// 所以这里刻意**不做**四件事：
    ///   · 不写 <see cref="Entries"/>；
    ///   · 不改 <see cref="BatchItems"/> 与任何一项的状态；
    ///   · 不设 <see cref="ArchiveFilePath"/> / <see cref="LastExtraction"/>；
    ///   · 不缓存其它包 —— 只读当前选中这一个，用完即弃。
    ///
    /// 异常**不吞**：读失败的具体原因由调用方（视图）弹窗告知用户。
    /// 但 <see cref="ArchiveEncryptedException"/> 会先走一次密码重试，用户取消则返回空列表。
    /// </summary>
    public async Task<IReadOnlyList<ArchiveEntryInfo>> ReadBatchAssistantEntriesAsync(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || IsBusy)
        {
            return [];
        }

        IsBusy = true;
        StatusText = Localization.T($"文件助手正在读取「{Path.GetFileName(archivePath)}」…");

        try
        {
            IReadOnlyList<ArchiveEntryInfo> entries = [];

            var opened = await RunWithPasswordAsync(archivePath, async password =>
                entries = await Task.Run(() => _archiveService.OpenArchive(archivePath, password)));

            StatusText = opened
                ? Localization.T($"文件助手已读取「{Path.GetFileName(archivePath)}」（共 {entries.Count} 个文件）")
                : "已取消（加密压缩包需要密码）。";

            return opened ? entries : [];
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 批量解压：筛出队列里可解压的项，交给共享核心逐个解压。
    /// </summary>
    /// <param name="baseDirectory">
    /// 目标根目录；<see langword="null"/> 表示各自解到包所在目录下的「包名_解压后」。
    /// </param>
    private async Task ExtractBatchAsync(string? baseDirectory)
    {
        // 跳过 / 取消过的项也算"待处理"：用户再点一次解压时它们应当被重新尝试
        // （目标目录已有内容会再次确认，这次可以选择替换）。
        var targets = BatchItems
            .Where(static i => i.State is BatchItemState.Ready or BatchItemState.Cancelled or BatchItemState.Skipped)
            .ToArray();
        await StartBatchExtractAsync(targets, baseDirectory, exactDestination: null);
    }

    /// <summary>
    /// 开启一批解压并建立处理记录。记录里的目标位置是**本次实际会写的目录**，
    /// 与逐项解压时算出来的完全一致（含"解压到桌面"这类自定义根目录）。
    /// </summary>
    private async Task StartBatchExtractAsync(
        IReadOnlyList<BatchArchiveItem> targets,
        string? baseDirectory,
        string? exactDestination)
    {
        if (targets.Count == 0)
        {
            StatusText = "没有可解压的压缩包。";
            RaiseCompleted(ExtractionResult.Failed, "批量队列中没有可解压的压缩包。");
            return;
        }

        var run = BeginProcessing(ProcessingOperation.Extract, targets.Count == 1 ? "解压" : "批量解压");

        foreach (var item in targets)
        {
            run.Track(item, item.FilePath, BatchDestination(item, baseDirectory, exactDestination), item.FileName);
        }

        // 重试用当时的目标位置与确认策略，不读之后被改动的界面状态。
        run.RetryFailed = () => RetryBatchExtractAsync(run, baseDirectory, exactDestination);
        PublishProcessing(run);

        await ExtractBatchItemsAsync(run, targets, baseDirectory, exactDestination);
    }

    /// <summary>「仅重试失败」在批量解压上的落点：只把失败项重新送进同一个核心。</summary>
    private async Task RetryBatchExtractAsync(
        ProcessingRun run, string? baseDirectory, string? exactDestination)
    {
        var failed = run.Records
            .Where(static r => r.State == ProcessingState.Failed)
            .Select(static r => r.Tag)
            .OfType<BatchArchiveItem>()
            .ToArray();

        if (failed.Length == 0)
        {
            return;
        }

        ResetFailedForRetry(run);
        await ExtractBatchItemsAsync(run, failed, baseDirectory, exactDestination);
    }

    /// <summary>某一项本次实际会写到的目录（与解压循环里的推导保持同一处）。</summary>
    private static string BatchDestination(
        BatchArchiveItem item, string? baseDirectory, string? exactDestination)
        => exactDestination ?? (baseDirectory is null
            ? item.OutputDirectory
            : Path.Combine(baseDirectory, ArchiveInput.GetArchiveBaseName(item.FilePath) + "_解压后"));

    /// <summary>
    /// 批量解压共享核心：逐个解压 <paramref name="targets"/>，并实时更新每项状态与处理记录。
    ///
    /// 只处理调用方给的那一份列表（整批筛出来的，或重试时的失败项），
    /// 不在内部遍历队列 —— 重试就不会碰到已成功的项。
    /// 单个包失败不会中断整批 —— 用户选 20 个包，不该因为第 3 个损坏就全部停下。
    /// 结束时汇总成功/失败数量。
    /// </summary>
    private async Task ExtractBatchItemsAsync(
        ProcessingRun run,
        IReadOnlyList<BatchArchiveItem> targets,
        string? baseDirectory,
        string? exactDestination)
    {

        using var busy = EnterBusy();

        // 队列控制（暂停 / 继续）的入账：从这里开始到方法结束（含取消 / 失败）都算"有一批在跑"，
        // 并在 finally 里归零 —— 结束重置暂停状态就是靠这个计数回到 0。
        EnterBatchExtractRun();
        _batchExecutionOrder = targets.ToList(); targets = _batchExecutionOrder;

        ProgressValue = 0;
        ProgressText = "0%";

        // 已有取消令牌（重试由外层持有时）就复用，不覆盖 —— 否则取消按钮会指向被丢弃的令牌
        _cts ??= new CancellationTokenSource();
        var cts = _cts;

        var dispatcher = Application.Current.Dispatcher;
        var succeeded = 0;
        var failed = 0;
        var skipped = 0;
        var cancelled = false;

        try
        {
            for (var i = 0; i < targets.Count; i++)
            {
                _batchNextIndex = i;
                NotifyBatchQueueState();
                if (cts.IsCancellationRequested)
                {
                    // 还没轮到的项按"已取消"收尾，避免它们一直显示"待解压"却没人再处理
                    MarkPendingTargetsCancelled(targets, i);
                    MarkRecordsCancelled(run, targets, i);
                    cancelled = true;
                    break;
                }

                // 暂停闸门（只在这里等，也就是"两个包之间"）：
                // · 上一个包已经解完，正在解压的那一个**绝不会被中断**；
                // · 暂停期间点「取消」会立刻抛 OperationCanceledException 结束整批，
                //   由本方法的 finally 调用 ExitBatchExtractRun 重置暂停状态。
                try
                {
                    await WaitWhileBatchQueuePausedAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    // 暂停 → 取消：与"循环开头发现已取消"同样收尾，还没轮到的项一律标成已取消
                    MarkPendingTargetsCancelled(targets, i);
                    MarkRecordsCancelled(run, targets, i);
                    cancelled = true;
                    break;
                }

                var item = targets[i];
                var record = run.For(item);
                var destination = BatchDestination(item, baseDirectory, exactDestination);

                // ⓪ 目标目录预检：只有"用户显式给这一项填了目录"且目录不存在时才提醒；
                //    默认的「包名_解压后」与「解压到桌面」推导出的目录保持既有的自动创建逻辑。
                var userSpecified = baseDirectory is null
                                    && exactDestination is null
                                    && item.HasCustomOutputDirectory;

                if (!await ConfirmOutputDirectoryAsync(destination, userSpecified, "解压"))
                {
                    item.State = BatchItemState.Skipped;
                    item.Detail = "已跳过：未找到对应文件夹";
                    SetRecordState(record, ProcessingState.Skipped, item.Detail);
                    skipped++;

                    ProgressValue = (i + 1) * 100.0 / targets.Count;
                    ProgressText = $"{ProgressValue:F0}%";
                    continue;
                }

                SetRecordState(record, ProcessingState.Running, $"正在解压 → {destination}");

                // 写入前确认：目录已有内容时先问，默认取消。
                // 跳过 / 取消都在这里收尾，绝不进入真正的解压调用。
                var replace = DirectoryHasEntries(destination);
                var extractor = await PrepareExtractionAsync(item.FilePath, destination, replace);
                if (replace)
                {
                    // 等暂停期间不要把确认框弹出来：那会让"暂停"变成"对话框堵在屏幕中间"，
                    // 而且用户此时的答案多半是针对被打断的那一项，不是这一项。
                    try
                    {
                        await WaitWhileBatchQueuePausedAsync(cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        MarkPendingTargetsCancelled(targets, i);
                        MarkRecordsCancelled(run, targets, i);
                        cancelled = true;
                        break;
                    }

                    var conflict = ResolveOutputConflict(
                        destination, OutputConflictKind.ExistingDirectoryContent, "解压");

                    if (conflict == OutputConflictDecision.Skip)
                    {
                        item.State = BatchItemState.Skipped;
                        item.Detail = "已跳过：输出目录已有内容，未覆盖";
                        SetRecordState(record, ProcessingState.Skipped, item.Detail);
                        skipped++;

                        ProgressValue = (i + 1) * 100.0 / targets.Count;
                        ProgressText = $"{ProgressValue:F0}%";
                        continue;
                    }

                    if (conflict == OutputConflictDecision.Cancel)
                    {
                        // 取消：当前项与还没轮到的项都按"已取消"收尾，停止后续写入
                        MarkPendingTargetsCancelled(targets, i);
                        MarkRecordsCancelled(run, targets, i);
                        cancelled = true;
                        break;
                    }
                }

                // 开始解压：旧会话作废；写入前记下目标目录是不是本次才出现的
                item.OrganizeSession = null;
                var destinationWasCreated = !Directory.Exists(destination);

                item.LastOutputDirectory = destination;
                item.State = BatchItemState.Extracting;
                item.Detail = "解压中…";

                // 整批进度：已完成包数 + 当前包内进度
                var index = i;
                var progress = new Progress<double>(percent => dispatcher.BeginInvoke(() =>
                {
                    var overall = (index + (percent / 100.0)) * 100.0 / targets.Count;
                    ProgressValue = overall;
                    ProgressText = $"{overall:F0}%";
                    StatusText = Localization.T($"正在解压（{index + 1}/{targets.Count}）：{item.FileName}");
                }));

                try
                {
                    // 加密包会在弹框拿到密码后自动重试；用户取消则跳过这一个、继续下一个
                    var ok = await RunWithPasswordAsync(item.FilePath, password =>
                        extractor.ExtractToDirectoryAsync(
                            item.FilePath, destination, progress, cts.Token, password));

                    if (!ok)
                    {
                        item.State = BatchItemState.Cancelled;
                        item.Detail = "需要密码（已取消）";
                        SetRecordState(record, ProcessingState.Cancelled, item.Detail);
                        cancelled = true;
                        continue;
                    }

                    // 记下**真实**目标目录，供「打开目录」与处理记录使用
                    item.LastOutputDirectory = destination;
                    item.State = BatchItemState.Done;
                    item.Detail = destination;
                    item.OrganizeSession = new ExtractionSession(
                        item.FilePath, destination, destinationWasCreated, DateTimeOffset.UtcNow);
                    SetRecordState(record, ProcessingState.Success, $"已解压到 {destination}", destination);
                    succeeded++;
                }
                catch (OperationCanceledException)
                {
                    item.State = BatchItemState.Cancelled;
                    item.Detail = "已取消";
                    SetRecordState(record, ProcessingState.Cancelled, "已取消");
                    MarkPendingTargetsCancelled(targets, i + 1);
                    MarkRecordsCancelled(run, targets, i + 1);
                    cancelled = true;
                    break;
                }
                catch (Exception ex) when (ex is ArchiveServiceException or IOException or UnauthorizedAccessException)
                {
                    // 单包失败：记录原因后继续处理下一个
                    item.State = BatchItemState.Failed;
                    item.Detail = ex.Message;
                    SetRecordState(record, ProcessingState.Failed, ex.Message);
                    failed++;
                }

                ProgressValue = (i + 1) * 100.0 / targets.Count;
                ProgressText = $"{ProgressValue:F0}%";
            }
        }
        finally
        {
            // 只有本核心自己创建的令牌才在这里释放；外层（重试）持有的由外层释放
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
                cts.Dispose();
            }

            // 无论正常结束、失败还是取消，都要退出"队列正在跑"的状态：
            // 计数归零时同步把暂停闸门清掉（结束重置），否则下一次解压会一直停在暂停上。
            ExitBatchExtractRun();
        }

        if (cancelled)
        {
            StatusText = Localization.T($"已取消：完成 {succeeded} 个，跳过 {skipped} 个，{failed} 个失败。");
            FinishProcessing(ExtractionResult.Cancelled, StatusText);
            RaiseCompleted(ExtractionResult.Cancelled, StatusText);
            return;
        }

        ProgressValue = 100;
        ProgressText = "100%";

        var summary = targets.Count == 1
            ? (failed > 0
                ? Localization.T($"解压失败：{targets[0].Detail}")
                : skipped > 0
                    ? Localization.T($"已跳过：{targets[0].FileName}（输出目录已有内容，未覆盖）")
                    : Localization.T($"解压完成：{targets[0].FileName}"))
            : failed == 0 && skipped == 0
                ? Localization.T($"批量解压完成：{succeeded} 个压缩包全部成功。")
                : Localization.T($"批量解压结束：成功 {succeeded} 个，跳过 {skipped} 个，失败 {failed} 个（见列表标注）。");

        StatusText = summary;

        // 完成后明确下一步：只有成功项才拿得到可整理的会话
        var message = succeeded > 0
            ? summary + "\n\n下一步：在成功项所在行点「整理文件」预览并确认整理。"
            : summary;

        // 一个都没成功、但有跳过项时结果用 Skipped（确实没做任何写入），不要误报成完成
        var result = failed > 0
            ? ExtractionResult.Failed
            : succeeded == 0 && skipped > 0
                ? ExtractionResult.Skipped
                : ExtractionResult.Success;

        FinishProcessing(result, message);
        RaiseCompleted(result, message);
    }

    /// <summary>把还没轮到的目标项标成"已取消"（它们不会再被本次流程处理）。</summary>
    private static void MarkPendingTargetsCancelled(IReadOnlyList<BatchArchiveItem> targets, int fromIndex)
    {
        for (var i = fromIndex; i < targets.Count; i++)
        {
            var pending = targets[i];
            if (pending.State is BatchItemState.Ready or BatchItemState.Pending)
            {
                pending.State = BatchItemState.Cancelled;
                pending.Detail = "已取消";
            }
        }
    }

    /// <summary>清空批量队列。</summary>
    private void ClearBatch()
    {
        if (BatchItems.Count == 0)
        {
            return;
        }

        foreach (var item in BatchItems) _passwordCache.Forget(item.FilePath);
        BatchItems.Clear();
        OnPropertyChanged(nameof(BatchSummary));
        OnPropertyChanged(nameof(IsBatchMode));
    }

    /// <summary>清空单包条目列表。</summary>
    private void ClearEntries()
    {
        if (Entries.Count > 0)
        {
            Entries.Clear();
        }
    }

    /// <summary>筛选谓词：文件名包含关键字（不区分大小写）。</summary>
    private bool MatchesSearch(object item)
    {
        if (item is not ArchiveEntryInfo candidate) return false;
        if (BrowserDirectory.Length > 0 && !candidate.FileName.Replace('\\', '/').StartsWith(BrowserDirectory, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrWhiteSpace(SearchText))
        {
            return true;
        }

        return item is ArchiveEntryInfo entry
               && entry.FileName.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 只解压选中的若干条目。
    ///
    ///
    /// "哪些行被选中"是 DataGrid 的状态，ViewModel 拿不到，所以由视图把
    /// 选中项的名字传进来；比在 ViewModel 里再维护一份选中集合更简单，
    /// 也不会出现两份状态不同步。
    /// </summary>
    /// <param name="entryKeys">选中条目的名字（与 <see cref="ArchiveEntryInfo.FileName"/> 一致）。</param>
    public async Task ExtractSelectedAsync(IReadOnlyCollection<string> entryKeys)
    {
        ArgumentNullException.ThrowIfNull(entryKeys);

        if (IsBusy || entryKeys.Count == 0)
        {
            return;
        }

        var archivePath = ArchiveFilePath;
        if (string.IsNullOrWhiteSpace(archivePath))
        {
            return;
        }

        var selected = Entries
            .Where(e => entryKeys.Contains(e.FileName, StringComparer.Ordinal))
            .ToArray();

        if (selected.Length == 0)
        {
            StatusText = "选中的条目已不在当前列表中，请重新选择。";
            return;
        }

        var outputDirectory = string.IsNullOrWhiteSpace(OutputDirectory)
            ? BuildOutputDirectory(archivePath)
            : OutputDirectory;

        // 输出目录是不是用户显式给的：决定要不要在操作前提醒"未找到对应文件夹"。
        var userSpecified = IsOutputDirectoryUserSpecified;

        var run = BeginProcessing(ProcessingOperation.Extract, "解压选中项");
        var record = run.Track(
            "selected:" + archivePath, archivePath, outputDirectory, $"选中 {selected.Length} 项");

        // 重试同样只做这一次选中的条目，且用当时的包 / 目录 / 条目快照。
        run.RetryFailed = () => ExtractSelectedCoreAsync(record, archivePath, outputDirectory, selected, userSpecified);
        PublishProcessing(run);

        await ExtractSelectedCoreAsync(record, archivePath, outputDirectory, selected, userSpecified);
    }

    /// <summary>「仅解压选中」的可重试核心（目录预检 → 冲突 → 密码 → 解压）。</summary>
    private async Task ExtractSelectedCoreAsync(
        ProcessingRecord record,
        string archivePath,
        string outputDirectory,
        IReadOnlyCollection<ArchiveEntryInfo> selected,
        bool userSpecified)
    {
        // ⓪ 目标目录预检：用户显式输入 / 选择的目录不存在时先提醒（默认目录保持自动创建）。
        if (!await ConfirmOutputDirectoryAsync(outputDirectory, userSpecified, "解压"))
        {
            var missing = Localization.T($"未找到对应文件夹：{outputDirectory}");
            SetRecordState(record, ProcessingState.Cancelled, missing);
            FinishProcessing(ExtractionResult.Cancelled, missing);
            RaiseCompleted(ExtractionResult.Cancelled, missing);
            return;
        }

        // ② 写入前确认：目标目录已有内容时先问，默认取消（与整包解压同一套判定）。
        var replace = DirectoryHasEntries(outputDirectory);
        var extractor = await PrepareExtractionAsync(archivePath, outputDirectory, replace, selected);
        if (replace)
        {
            var conflict = ResolveOutputConflict(
                outputDirectory, OutputConflictKind.ExistingDirectoryContent, "解压");

            if (conflict != OutputConflictDecision.Replace)
            {
                var skipped = conflict == OutputConflictDecision.Skip;
                var conflictMessage = skipped
                    ? Localization.T($"已跳过解压：输出目录已有内容，未覆盖「{outputDirectory}」。")
                    : Localization.T($"已取消解压：输出目录已有内容，未写入「{outputDirectory}」。");

                StatusText = conflictMessage;
                SetRecordState(record, skipped ? ProcessingState.Skipped : ProcessingState.Cancelled, conflictMessage);
                FinishProcessing(skipped ? ExtractionResult.Skipped : ExtractionResult.Cancelled, conflictMessage);
                RaiseCompleted(skipped ? ExtractionResult.Skipped : ExtractionResult.Cancelled, conflictMessage);
                return;
            }
        }

        try
        {
            Directory.CreateDirectory(outputDirectory);
        }
        catch (Exception ex)
        {
            StatusText = Localization.T($"无法创建输出目录：{ex.Message}");
            SetRecordState(record, ProcessingState.Failed, StatusText);
            FinishProcessing(ExtractionResult.Failed, StatusText);
            RaiseCompleted(ExtractionResult.Failed, StatusText);
            return;
        }

        IsBusy = true;
        ProgressValue = 0;
        ProgressText = "0%";
        _cts = new CancellationTokenSource();
        SetRecordState(record, ProcessingState.Running, $"正在解压 {selected.Count} 项 → {outputDirectory}");

        var dispatcher = Application.Current.Dispatcher;
        var progress = new Progress<double>(percent => dispatcher.BeginInvoke(() =>
        {
            ProgressValue = percent;
            ProgressText = $"{percent:F0}%";
            StatusText = Localization.T($"正在解压选中项（{percent:F0}%）…");
        }));

        try
        {
            var keys = selected.Select(static e => e.FileName).ToArray();

            var ok = await RunWithPasswordAsync(archivePath, password =>
                extractor.ExtractEntriesAsync(
                    archivePath, outputDirectory, keys, progress, _cts.Token, password));

            if (!ok)
            {
                StatusText = "已取消解压（未提供密码）。";
                SetRecordState(record, ProcessingState.Cancelled, "需要密码（已取消）");
                FinishProcessing(ExtractionResult.Cancelled, "已取消解压：加密压缩包需要密码。");
                RaiseCompleted(ExtractionResult.Cancelled, "已取消解压：加密压缩包需要密码。");
                return;
            }

            ProgressValue = 100;
            ProgressText = "100%";

            var message = $"已解压选中的 {selected.Count} 个文件。\n输出目录：{outputDirectory}";
            StatusText = Localization.T($"已解压选中的 {selected.Count} 个文件 → {outputDirectory}");
            SetRecordState(
                record, ProcessingState.Success,
                $"已解压 {selected.Count} 项到 {outputDirectory}", outputDirectory);
            FinishProcessing(ExtractionResult.Success, message);
            RaiseCompleted(ExtractionResult.Success, message);
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消解压。";
            SetRecordState(record, ProcessingState.Cancelled, "已取消");
            FinishProcessing(ExtractionResult.Cancelled, "解压已取消。");
            RaiseCompleted(ExtractionResult.Cancelled, "解压已取消。");
        }
        catch (ArchiveServiceException ex)
        {
            StatusText = Localization.T($"解压失败：{ex.Message}");
            SetRecordState(record, ProcessingState.Failed, ex.Message);
            FinishProcessing(ExtractionResult.Failed, StatusText);
            RaiseCompleted(ExtractionResult.Failed, StatusText);
        }
        catch (Exception ex)
        {
            StatusText = Localization.T($"解压失败：{ex.Message}");
            SetRecordState(record, ProcessingState.Failed, ex.Message);
            FinishProcessing(ExtractionResult.Failed, StatusText);
            RaiseCompleted(ExtractionResult.Failed, StatusText);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>清空搜索关键字。</summary>
    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    /// <summary>

    ///

    /// </summary>
    private async Task ExtractToAsync(string outputDirectory, bool userSpecified)
    {
        var archivePath = ArchiveFilePath!;
        var entries = Entries.ToArray();

        var run = BeginProcessing(ProcessingOperation.Extract, "解压");
        var record = run.Track(archivePath, archivePath, outputDirectory, Path.GetFileName(archivePath));

        // 重试用当时的包 / 目录 / 条目快照，不读之后被改动的界面状态。
        run.RetryFailed = () => ExtractArchiveToAsync(record, archivePath, outputDirectory, entries, userSpecified);
        PublishProcessing(run);

        await ExtractArchiveToAsync(record, archivePath, outputDirectory, entries, userSpecified);
    }

    /// <summary>
    /// 单个压缩包解压的可重试核心：输出冲突 → 密码 → 解压。
    ///
    /// 全程只用传入的快照参数，因此「仅重试失败」不会偷用新的设置或新读的条目。
    /// </summary>
    private async Task ExtractArchiveToAsync(
        ProcessingRecord record,
        string archivePath,
        string outputDirectory,
        IReadOnlyCollection<ArchiveEntryInfo> entries,
        bool userSpecified)
    {
        // ⓪ 目标目录预检：用户显式输入 / 选择的目录不存在时先提醒"未找到对应文件夹"
        //    （默认目录不经过这里，保持既有的自动创建逻辑）。
        //    探测在线程池上做：断开的网络路径 / 掉线的盘符不会卡住 UI 线程。
        if (!await ConfirmOutputDirectoryAsync(outputDirectory, userSpecified, "解压"))
        {
            var missing = Localization.T($"未找到对应文件夹：{outputDirectory}");
            SetRecordState(record, ProcessingState.Cancelled, missing);
            FinishProcessing(ExtractionResult.Cancelled, missing);
            RaiseCompleted(ExtractionResult.Cancelled, missing);
            return;
        }

        // ② 写入前确认：目标目录已有内容时先问，默认取消。
        //
        // 确认只对弹窗前已存在、且在写入前没有变化的同名文件生效。
        var replace = DirectoryHasEntries(outputDirectory);
        var extractor = await PrepareExtractionAsync(archivePath, outputDirectory, replace, entries);
        if (replace)
        {
            var conflict = ResolveOutputConflict(
                outputDirectory, OutputConflictKind.ExistingDirectoryContent, "解压");

            if (conflict != OutputConflictDecision.Replace)
            {
                var skipped = conflict == OutputConflictDecision.Skip;
                var conflictMessage = skipped
                    ? Localization.T($"已跳过解压：输出目录已有内容，未覆盖「{outputDirectory}」。")
                    : Localization.T($"已取消解压：输出目录已有内容，未写入「{outputDirectory}」。");

                StatusText = conflictMessage;
                SetRecordState(record, skipped ? ProcessingState.Skipped : ProcessingState.Cancelled, conflictMessage);
                FinishProcessing(skipped ? ExtractionResult.Skipped : ExtractionResult.Cancelled, conflictMessage);
                RaiseCompleted(skipped ? ExtractionResult.Skipped : ExtractionResult.Cancelled, conflictMessage);
                return;
            }
        }

        // 记住这个目录是不是本次新建的：智能整理只对"本次新建的空目录"开放移动，
        // 复用一个旧目录时里面可能还躺着上次的文件，无法保证只动本次解出来的东西。
        var destinationWasCreated = !Directory.Exists(outputDirectory);

        try
        {
            Directory.CreateDirectory(outputDirectory);
        }
        catch (Exception ex)
        {
            StatusText = Localization.T($"无法创建输出目录：{ex.Message}");
            SetRecordState(record, ProcessingState.Failed, StatusText);
            FinishProcessing(ExtractionResult.Failed, StatusText);
            RaiseCompleted(ExtractionResult.Failed, StatusText);
            return;
        }

        IsBusy = true;
        ProgressValue = 0;
        ProgressText = "0%";
        _cts = new CancellationTokenSource();

        // 新的解压开始：先作废上一次的会话，失败/取消时不留下"可整理的目录"
        LastExtraction = null;
        SetRecordState(record, ProcessingState.Running, $"正在解压 → {outputDirectory}");

        // Progress<double> 的回调经 Dispatcher 封送回 UI 线程后，再更新进度条与百分比文字
        var dispatcher = Application.Current.Dispatcher;
        var progress = new Progress<double>(percent => dispatcher.BeginInvoke(() =>
        {
            ProgressValue = percent;
            ProgressText = $"{percent:F0}%";
        }));

        try
        {
            // 带密码重试：加密包先失败一次，弹框拿到密码后自动继续（见 RunWithPasswordAsync）
            var ok = await RunWithPasswordAsync(archivePath, password =>
                extractor.ExtractToDirectoryAsync(
                    archivePath, outputDirectory, progress, _cts.Token, password));

            if (!ok)
            {
                StatusText = "已取消解压（未提供密码）。";
                SetRecordState(record, ProcessingState.Cancelled, "需要密码（已取消）");
                FinishProcessing(ExtractionResult.Cancelled, "已取消解压：加密压缩包需要密码。");
                RaiseCompleted(ExtractionResult.Cancelled, "已取消解压：加密压缩包需要密码。");
                return;
            }

            ProgressValue = 100;
            ProgressText = "100%";
            StatusText = Localization.T($"解压完成！输出目录：{outputDirectory}");

            // 记下这次解压：智能整理据此判断"要整理哪个目录、能不能移动"
            LastExtraction = new ExtractionSession(
                archivePath, outputDirectory, destinationWasCreated, DateTimeOffset.UtcNow);

            SetRecordState(record, ProcessingState.Success, $"已解压到 {outputDirectory}", outputDirectory);
            FinishProcessing(ExtractionResult.Success, StatusText);
            RaiseCompleted(ExtractionResult.Success,
                $"解压完成！\n输出目录：{outputDirectory}\n\n下一步：点顶部「文件助手」预览整理建议，确认后再移动文件。");
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消解压。";
            SetRecordState(record, ProcessingState.Cancelled, "已取消");
            FinishProcessing(ExtractionResult.Cancelled, "解压已取消。");
            RaiseCompleted(ExtractionResult.Cancelled, "解压已取消。");
        }
        catch (ArchiveEncryptedException ex)
        {
            // 走到这里说明用户没能给出正确密码（取消会走上面的分支），措辞要与"取消"区分
            StatusText = Localization.T($"解压失败：{ex.Message}");
            SetRecordState(record, ProcessingState.Failed, ex.Message);
            FinishProcessing(ExtractionResult.Failed, StatusText);
            RaiseCompleted(ExtractionResult.Failed, StatusText);
        }
        catch (ArchiveServiceException ex)
        {
            // 业务异常（不存在 / 不支持 / 损坏）→ 友好提示
            StatusText = Localization.T($"解压失败：{ex.Message}");
            SetRecordState(record, ProcessingState.Failed, ex.Message);
            FinishProcessing(ExtractionResult.Failed, StatusText);
            RaiseCompleted(ExtractionResult.Failed, StatusText);
        }
        catch (Exception ex)
        {
            // 兜底：非预期异常也不让程序崩溃
            StatusText = Localization.T($"解压失败：{ex.Message}");
            SetRecordState(record, ProcessingState.Failed, ex.Message);
            FinishProcessing(ExtractionResult.Failed, StatusText);
            RaiseCompleted(ExtractionResult.Failed, StatusText);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    // ═══════════════════════════ 压缩（打包）模式 ═══════════════════════════

    /// <summary>压缩服务（可注入以便测试）。</summary>
    private readonly IArchiveCreateService _creator;

    /// <summary>
    /// 压缩流程重入闸门。
    ///
    /// <see cref="CanCreateArchive"/> 已经要求不忙，但命令的 CanExecute 只在
    /// 通知点刷新；命令行触发与界面连点都可能赶在同一拍进入核心流程。
    /// 这里再兜一层：同一时刻只允许一条压缩链在跑。
    /// </summary>
    private bool _createArchiveRunning;

    /// <summary>进度节流间隔（毫秒）：约 10 帧/秒，肉眼连续但不淹没 UI 消息队列。</summary>
    private const int ProgressThrottleMilliseconds = 100;

    /// <summary>上次把压缩进度推到界面的时间（<see cref="Environment.TickCount64"/> 口径，可用 Interlocked 读写）。</summary>
    private long _lastProgressDispatchTicks = long.MinValue;

    /// <summary>
    /// 本次压缩的进度是否已定稿（成功写 100% / 取消 / 失败）。
    ///
    /// 定稿后迟到的高频进度一律丢弃 —— 否则取消后界面会被一条晚到的 87% 拉回中间值，
    /// 看起来像"取消了还在跑"。
    /// </summary>
    private volatile bool _progressFinalized;
    private int _compressionProgressGeneration;

    /// <summary>上一次真正写到界面的整数百分比，避免同一格数字反复触发属性通知。</summary>
    private int _lastProgressPercent = -1;

    /// <summary>
    /// 是否为压缩模式（与其余模式互斥，视图只负责设 true）。
    /// 互斥关系集中在 ClearOtherModes 里维护，视图不需要知道别的模式。
    /// </summary>
    [ObservableProperty]
    private bool _isCreateMode;

    partial void OnIsCreateModeChanged(bool value)
    {
        if (value)
        {
            ClearOtherModes(nameof(IsCreateMode));
        }

        NotifyModeChanged();
    }

    /// <summary>是否为转换模式。</summary>
    [ObservableProperty]
    private bool _isConvertMode;

    partial void OnIsConvertModeChanged(bool value)
    {
        if (value)
        {
            ClearOtherModes(nameof(IsConvertMode));
        }

        NotifyModeChanged();
    }

    /// <summary>是否为图片转换模式。</summary>
    [ObservableProperty]
    private bool _isImageMode;

    partial void OnIsImageModeChanged(bool value)
    {
        if (value)
        {
            ClearOtherModes(nameof(IsImageMode));
        }

        NotifyModeChanged();
    }

    /// <summary>
    /// 把除 <paramref name="keep"/> 之外的模式全部关掉。
    ///
    /// 用模式名参数而不是写四组 if：以后加模式只改这一处，
    /// 不会出现"新模式忘了在别的分支里清掉"这种漏 —— 那会导致两个表单同时显示。
    /// </summary>
    private void ClearOtherModes(string keep)
    {
        if (keep != nameof(IsExtractMode) && IsExtractMode)
        {
            IsExtractMode = false;
        }

        if (keep != nameof(IsCreateMode) && IsCreateMode)
        {
            IsCreateMode = false;
        }

        if (keep != nameof(IsConvertMode) && IsConvertMode)
        {
            IsConvertMode = false;
        }

        if (keep != nameof(IsImageMode) && IsImageMode)
        {
            IsImageMode = false;
        }
    }

    /// <summary>
    /// 是否为解压模式。
    ///
    /// **解压也有自己的标志位**，不再用"其他三个都是 false"来推导。
    ///
    /// 为什么必须这样：推导式写法有个隐蔽的死角 —— 点回解压时，
    /// 处理器只能设 <c>IsCreateMode = false</c>（因为它没有自己的字段），
    /// 而那个值本来就已经是 false，**赋值没有引起变化，MVVM 工具包就不会触发通知**，
    /// 于是 <c>IsExtractMode</c> 不刷新、界面卡在原来那个模式上。
    ///
    /// 症状很有迷惑性：点「压缩 / 文档转换 / 图片转换」都正常，
    /// **只有点回「解压」不管用**（实测复现）。改成真实字段后四个模式完全对称。
    /// </summary>
    [ObservableProperty]
    private bool _isExtractMode = true;

    partial void OnIsExtractModeChanged(bool value)
    {
        if (value)
        {
            ClearOtherModes(nameof(IsExtractMode));
        }

        NotifyModeChanged();
    }

    /// <summary>模式切换后的统一通知。</summary>
    private void NotifyModeChanged()
    {
        // IsExtractMode 现在是真字段，通知由它自己的 setter 负责；
        // 这里只处理派生属性与状态栏
        // 四个模式共用同一个进度区与状态栏，语义不同
        OnPropertyChanged(nameof(ProgressVerb));

        // 切模式时把状态栏提示也切过去：在压缩界面看到"拖拽压缩包到虚线区域"
        // 会让人以为功能没生效
        if (!IsBusy)
        {
            StatusText = IdleHintFor(CurrentOperation);
        }
    }

    private enum WorkOperation { Extract, Compress, ConvertDocument, ConvertImage }
    private WorkOperation CurrentOperation => IsCreateMode ? WorkOperation.Compress
        : IsConvertMode ? WorkOperation.ConvertDocument
        : IsImageMode ? WorkOperation.ConvertImage
        : WorkOperation.Extract;

    private string? _lastIdleHint;
    private string IdleHintFor(WorkOperation operation)
    {
        var hint = operation switch
        {
            WorkOperation.Compress => CreateIdleHint,
            WorkOperation.ConvertDocument => ConvertIdleHint,
            WorkOperation.ConvertImage => ImageIdleHint,
            _ => ExtractIdleHint,
        };

        return _lastIdleHint = Localization.Get(hint);
    }

    /// <summary>进度动词，供进度区标题使用。</summary>
    public string ProgressVerb => Localization.Get(IsCreateMode ? "压缩"
        : IsConvertMode || IsImageMode ? "转换"
        : "解压");

    /// <summary>待压缩的源文件 / 文件夹。</summary>
    public ObservableCollection<string> SourcePaths { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateArchiveCommand))]
    private string? _destinationPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormatSummary))]
    [NotifyPropertyChangedFor(nameof(SelectedFormatOption))]
    private ArchiveWriteFormat _selectedFormat = ArchiveWriteFormat.Zip;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedLevelOption))]
    private ArchiveCompressionLevel _selectedLevel = ArchiveCompressionLevel.Normal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedVolumeSizeOption))]
    [NotifyPropertyChangedFor(nameof(VolumeSummary))]
    private ArchiveVolumeSize _selectedVolumeSize = ArchiveVolumeSize.None;

    /// <summary>
    /// 可选压缩格式（供下拉框绑定）。
    /// 用 EnumOption 包装而不是直接绑枚举：WPF 绑定不认扩展方法，直接绑会显示空白。
    /// </summary>
    public IReadOnlyList<EnumOption<ArchiveWriteFormat>> AvailableFormats =>
        ArchiveWriteFormats.All
            .Select(f => new EnumOption<ArchiveWriteFormat>(f, Localization.Get(ArchiveWriteFormats.DisplayName(f))))
            .ToList();

    /// <summary>可选压缩级别（同样包装成 EnumOption）。</summary>
    public IReadOnlyList<EnumOption<ArchiveCompressionLevel>> AvailableLevels =>
        new[] { ArchiveCompressionLevel.Fast, ArchiveCompressionLevel.Normal, ArchiveCompressionLevel.Maximum }
            .Select(l => new EnumOption<ArchiveCompressionLevel>(l, Localization.Get(l.DisplayName())))
            .ToList();

    /// <summary>可选分卷大小（同样包装成 EnumOption）。</summary>
    public IReadOnlyList<EnumOption<ArchiveVolumeSize>> AvailableVolumeSizes =>
        ArchiveVolumeSizes.All
            .Select(s => new EnumOption<ArchiveVolumeSize>(s, Localization.Get(s.DisplayName())))
            .ToList();

    /// <summary>分卷设置说明，显示在下拉框下方。</summary>
    public string VolumeSummary
    {
        get
        {
            if (SelectedVolumeSize == ArchiveVolumeSize.None)
            {
                return Localization.Get("不分卷，输出单个压缩包。");
            }

            // 把"怎么用"一并说清：分卷最容易卡住的地方不是切，而是收件人
            // 不知道要收集全部卷、也不知道该点哪一卷。
            //
            // ⚠️ 必须是**一个完整的插值字符串字面量**，不能用 + 拼普通字符串：
            // 一旦拼接，表达式的静态类型就退化成 string，
            // Localization.T 要的是 FormattableString（靠它拿到未填充的模板当键），
            // 编译期直接报 CS1503。Localization.cs 的注释里记着同一个坑。
            return Localization.T($"每卷最大 {SelectedVolumeSize.DisplayName()}。把全部卷放在同一个文件夹里，双击 .001 那一卷即可正常解压。");
        }
    }

    /// <summary>当前所选格式的能力说明，显示在格式下拉框下方。</summary>
    public string FormatSummary
    {
        get
        {
            var format = SelectedFormat;
            if (format == ArchiveWriteFormat.SevenZip)
                return Localization.Get("7z 写入：逐文件 LZMA，支持空目录；暂不支持密码、固实压缩和分卷。");

            if (ArchiveWriteFormats.IsSingleFileOnly(format))
            {
                return Localization.Get("该格式只能压缩单个文件；多个文件或文件夹请选 ZIP 或 tar.gz。");
            }

            return format == ArchiveWriteFormat.Tar
                ? Localization.Get("仅打包、不压缩，体积基本不变，主要用于 Unix 归档。")
                : Localization.Get("支持多文件与文件夹，会自动递归包含子目录。");
        }
    }

    /// <summary>源列表为空时的提示（视图据此显示引导文案）。</summary>
    public bool HasSources => SourcePaths.Count > 0;

    /// <summary>缓存的源清单摘要文本（由后台统计写回，见 <see cref="RefreshSourceSummary"/>）。</summary>
    private string _sourceSummaryText = string.Empty;
    private (int Files, long Bytes)? _sourceTotals;

    private string FormatSourceSummary() => SourcePaths.Count == 0 ? string.Empty
        : _sourceTotals is { } totals
            ? Localization.T($"{SourcePaths.Count} 项来源 · 共 {totals.Files} 个文件 · 合计 {FormatSize(totals.Bytes)}")
            : Localization.T($"{SourcePaths.Count} 项来源");

    /// <summary>后台统计的取消源；来源变化时先取消上一轮。</summary>
    private CancellationTokenSource? _sourceSummaryCts;

    /// <summary>
    /// 统计轮次。每次来源变化 / 清空都 +1；后台统计回来时序号对不上就丢弃，
    /// 保证**旧摘要不会覆盖新摘要**（快速连加两个目录时最容易撞上）。
    /// </summary>
    private int _sourceSummaryGeneration;

    /// <summary>
    /// 源清单摘要（如「3 项来源 · 共 120 个文件 · 合计 1.2 GB」），可直接绑定。
    ///
    /// ⚠️ getter 必须是**纯读缓存**：WPF 会为了布局 / 测量反复读这个属性，
    /// 以前每次读都同步递归扫描整个目录树（<c>EstimateWorkload</c>），
    /// 大目录会把 UI 线程卡死。真正的统计放在后台线程，见 <see cref="RefreshSourceSummary"/>。
    /// </summary>
    public string SourceSummary => _sourceSummaryText;

    /// <summary>
    /// 重建源清单摘要：
    /// · 先取消上一轮统计（含正在递归枚举的那次）；
    /// · 立刻给一个只含项数的廉价占位文案，界面不空白；
    /// · 目录扫描（真实大小统计）放到线程池；
    /// · 只有序号仍是最新的那一轮才允许写回缓存。
    /// </summary>
    private void RefreshSourceSummary()
    {
        var generation = ++_sourceSummaryGeneration;

        var previous = _sourceSummaryCts;
        _sourceSummaryCts = null;
        if (previous is not null)
        {
            try { previous.Cancel(); } catch (ObjectDisposedException) { /* 已释放，忽略 */ }
        }

        _sourceTotals = null;
        _sourceSummaryText = FormatSourceSummary();
        OnPropertyChanged(nameof(SourceSummary));
        if (SourcePaths.Count == 0) return;

        var sources = SourcePaths.ToArray();
        var cts = new CancellationTokenSource();
        _sourceSummaryCts = cts;
        _ = RefreshSourceSummaryAsync(sources, generation, cts);
    }

    /// <summary>
    /// 后台统计一次源清单，成功后写回缓存。
    ///
    /// 统计失败（目录被删 / 无权限）只回退到"N 项来源"，绝不抛到 UI。
    /// 取消不写任何东西 —— 取消意味着有更新的一轮在跑，旧结论不许落地。
    /// </summary>
    private async Task RefreshSourceSummaryAsync(
        IReadOnlyList<string> sources, int generation, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            var (count, bytes) = await Task.Run(
                () => _creator.EstimateWorkload(sources, token), token).ConfigureAwait(true);

            if (generation != _sourceSummaryGeneration)
            {
                return;
            }

            _sourceTotals = (count, bytes);
            _sourceSummaryText = FormatSourceSummary();
            OnPropertyChanged(nameof(SourceSummary));
        }
        catch (OperationCanceledException)
        {
            // 已被更新的一轮取代：什么都不写
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 统计失败不该挡住界面（沿用原来的降级文案）
        }
        finally
        {
            // 只释放自己这一轮；_sourceSummaryCts 可能已经指向更新的一轮
            if (ReferenceEquals(_sourceSummaryCts, cts))
            {
                _sourceSummaryCts = null;
            }
            cts.Dispose();
        }
    }

    /// <summary>把文件 / 文件夹加入待压缩列表（由视图的对话框与拖放调用）。</summary>
    /// <summary>
    /// 供邮局柜台 Web 桥接设置解压输出目录（与界面上的“浏览输出目录”是同一条路径：
    /// 都写 <see cref="OutputDirectory"/>，因此输出冲突与取消流程完全一致）。
    /// </summary>
    internal void SetExtractionOutputDirectory(string? directory, bool userSpecified)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        OutputDirectory = directory;
        _outputDirectoryIsAutoDefault = !userSpecified;
    }
    public void AddSourcePaths(IEnumerable<string> paths)
    {
        var added = false;

        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            // 去重：同一个目录重复添加会让它被压两遍
            if (SourcePaths.Any(existing => string.Equals(
                    existing, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            SourcePaths.Add(path);
            added = true;
        }

        if (!added)
        {
            return;
        }

        OnPropertyChanged(nameof(HasSources));
        RefreshSourceSummary();
        CreateArchiveCommand.NotifyCanExecuteChanged();

        // 首次添加时自动推导输出路径，省掉一次手填
        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            DestinationPath = BuildDefaultDestination();
        }
    }

    /// <summary>移除一个来源。</summary>
    [RelayCommand]
    public void RemoveSource(string? path)
    {
        if (path is null || !SourcePaths.Remove(path))
        {
            return;
        }

        OnPropertyChanged(nameof(HasSources));
        RefreshSourceSummary();
        CreateArchiveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>清空来源列表。</summary>
    [RelayCommand]
    private void ClearSources()
    {
        if (SourcePaths.Count == 0)
        {
            return;
        }

        SourcePaths.Clear();
        OnPropertyChanged(nameof(HasSources));
        RefreshSourceSummary();
        CreateArchiveCommand.NotifyCanExecuteChanged();
    }

    private bool CanCreateArchive()
        => !IsBusy && SourcePaths.Count > 0 && !string.IsNullOrWhiteSpace(DestinationPath);

    /// <summary>“开始压缩”命令。</summary>
    [RelayCommand(CanExecute = nameof(CanCreateArchive))]
    private Task CreateArchiveAsync() => CreateArchiveCoreAsync();

    /// <summary>

    /// 结构与 <see cref="ExtractToAsync"/> 对称。
    /// </summary>
    internal string? CompressionPassword { get; private set; }
    public string CompressionPasswordLabel => Localization.Get(CompressionPassword is null ? "设置密码" : "已设置密码");
    internal void RefreshLocalizedUi()
    {
        if (!IsBusy && StatusText == _lastIdleHint)
        {
            StatusText = IdleHintFor(CurrentOperation);
        }

        // Keep selected formats, output names and engine decisions when the language changes.
        _sourceSummaryText = FormatSourceSummary();
        AvailableConvertTargets = new(AvailableConvertTargets.Select(target =>
            ConvertItem.LocalizeTarget(DocumentTargets.Get(target.Format))));
        foreach (var item in ConvertItems) item.RefreshLocalizedText();
        OnPropertyChanged(string.Empty);
        OnPropertyChanged(nameof(ConvertTarget));
    }
    internal void SetCompressionPassword(string? password)
    {
        if (!string.IsNullOrEmpty(password) && IsSevenZip) SelectedFormat = ArchiveWriteFormat.Zip;
        CompressionPassword = string.IsNullOrEmpty(password) ? null : password;
        OnPropertyChanged(nameof(CompressionPasswordLabel));
    }

    /// <summary>
    /// 一次压缩任务的参数快照。
    ///
    /// <see cref="HadPassword"/> 只记"是否设置过密码"，**不记密码本身** ——
    /// 重试加密压缩必须重新向用户确认（见 <see cref="RetryCreateArchiveAsync"/>）。
    /// </summary>
    private sealed record CreateSnapshot(
        IReadOnlyList<string> Sources,
        string Destination,
        ArchiveWriteFormat Format,
        ArchiveCompressionLevel Level,
        ArchiveVolumeSize Volume,
        bool HadPassword,
        bool SelfExtracting,
        bool PrivateNames);

    private async Task CreateArchiveCoreAsync()
    {
        if (IsBusy || _createArchiveRunning || SourcePaths.Count == 0) return;
        if (HideFileNames && string.IsNullOrEmpty(CompressionPassword))
        {
            StatusText = "请先点击“设置密码”，文件名保护不能在无密码时启用。";
            RaiseCompleted(ExtractionResult.Failed, StatusText); return;
        }
        if (CompressionPassword is not null && SelectedFormat != ArchiveWriteFormat.Zip)
        {
            StatusText = "只有 ZIP 支持设置密码，请改用 ZIP 或清除密码。";
            RaiseCompleted(ExtractionResult.Failed, StatusText);
            return;
        }

        var snapshot = new CreateSnapshot(
            SourcePaths.ToArray(),
            DestinationPath!,
            SelectedFormat,
            SelectedLevel,
            SelectedVolumeSize,
            CompressionPassword is not null,
            IsSelfExtracting,
            HideFileNames);

        var run = BeginProcessing(ProcessingOperation.Compress, "压缩");
        var displayName = snapshot.Sources.Count == 1
            ? Path.GetFileName(snapshot.Sources[0])
            : $"{Path.GetFileName(snapshot.Sources[0])} 等 {snapshot.Sources.Count} 项";
        var record = run.Track("compress", snapshot.Sources[0], snapshot.Destination, displayName);

        run.RetryFailed = () => RetryCreateArchiveAsync(run, record, snapshot);
        PublishProcessing(run);

        try
        {
            await RunCreateArchiveAsync(run, record, snapshot, CompressionPassword);
        }
        finally
        {
            // 密码用完即清：不在内存里留下上一次输入的密码（重试时会重新询问）。
            SetCompressionPassword(null);
        }
    }

    /// <summary>
    /// 压缩核心：输出冲突 → 进度 → 取消 → 异常处理。
    ///
    private async Task RunCreateArchiveAsync(
        ProcessingRun run, ProcessingRecord record, CreateSnapshot snapshot, string? password)
    {
        // ⓞ 重入保护：同一时刻只允许一条压缩流程（命令行触发 / 界面连点都算）
        if (_createArchiveRunning)
        {
            StatusText = "压缩已在进行中，请等待当前任务结束或取消后再试。";
            return;
        }

        _createArchiveRunning = true;

        IsBusy = true;
        ProgressValue = 0;
        ProgressText = "0%";
        var cts = new CancellationTokenSource();
        _cts = cts;
        SetRecordState(record, ProcessingState.Running, $"正在准备压缩 → {snapshot.Destination}");

        try
        {

            // ② 写入前确认：目标已存在时先问，默认取消。
            //    检查基名和任何已有分卷，第一卷缺失也不能静默覆盖后续分卷。
            var splitDestination = snapshot.Volume != ArchiveVolumeSize.None;
            var volumes = new List<string>();
            var existingOutput = ExistingArchiveOutput(snapshot.Destination, splitDestination, volumes);
            IEnumerable<string> targets = splitDestination ? volumes
                : existingOutput is null ? [] : [existingOutput];
            var approval = await Task.Run(() => OutputApproval.Capture(targets, cts.Token), cts.Token);

            if (existingOutput is not null)
            {
                var conflict = ResolveOutputConflict(
                    existingOutput, OutputConflictKind.ExistingFile, "压缩", volumes);

                if (conflict != OutputConflictDecision.Replace)
                {
                    var skipped = conflict == OutputConflictDecision.Skip;
                    var conflictMessage = skipped
                        ? Localization.T($"已跳过压缩：目标文件已存在，未覆盖「{existingOutput}」。")
                        : Localization.T($"已取消压缩：目标文件已存在，未写入「{existingOutput}」。");

                    StatusText = conflictMessage;
                    SetRecordState(record, skipped ? ProcessingState.Skipped : ProcessingState.Cancelled, conflictMessage);
                    FinishProcessing(skipped ? ExtractionResult.Skipped : ExtractionResult.Cancelled, conflictMessage);
                    RaiseCompleted(skipped ? ExtractionResult.Skipped : ExtractionResult.Cancelled, conflictMessage);
                    return;
                }
            }

            SetRecordState(record, ProcessingState.Running, $"正在压缩 → {snapshot.Destination}");
            BeginProgressOperations();

            // 高频进度回调经节流后才会落到 UI：压缩库按 64KB 块上报，
            // 大文件会在几秒内推入几万次 BeginInvoke，把消息队列塞满。
            var generation = _compressionProgressGeneration;
            var progress = new DirectCompressionProgress(percent => DispatchThrottledProgress(percent, generation));

            var options = new ArchiveCreateOptions(
                snapshot.Sources.ToList(),
                snapshot.Destination,
                snapshot.Format,
                snapshot.Level,
                IncludeRootFolder: true,
                VolumeSizeBytes: snapshot.Volume.ToBytes(),
                Password: password)
            {
                ApprovedOutputs = approval
            };

            var result = snapshot.SelfExtracting
                ? await CreateSelfExtractingAsync(options, progress, cts.Token)
                : snapshot.PrivateNames ? await PrivateZip.CreateAsync(options, progress, cts.Token)
                : await _creator.CreateAsync(options, progress, cts.Token);

            // 收尾：先标记"进度已定稿"，再写 100%，迟到的高频进度会被丢弃
            FinalizeProgressOperations(100);
            StatusText = result.Describe();
            SetRecordState(record, ProcessingState.Success, result.Describe(), snapshot.Destination);
            FinishProcessing(ExtractionResult.Success, result.Describe());
            RaiseCompleted(ExtractionResult.Success, result.Describe());
        }
        catch (OperationCanceledException)
        {
            // 取消也是终态：先把进度定稿，迟到的百分比不能再把状态带回中间值
            FinalizeProgressOperations(ProgressValue);
            StatusText = "已取消压缩。";
            SetRecordState(record, ProcessingState.Cancelled, "已取消");
            FinishProcessing(ExtractionResult.Cancelled, "压缩已取消。");
            RaiseCompleted(ExtractionResult.Cancelled, "压缩已取消。");
        }
        catch (ArchiveServiceException ex)
        {
            FinalizeProgressOperations(ProgressValue);
            StatusText = Localization.T($"压缩失败：{ex.Message}");
            SetRecordState(record, ProcessingState.Failed, ex.Message);
            FinishProcessing(ExtractionResult.Failed, StatusText);
            RaiseCompleted(ExtractionResult.Failed, StatusText);
        }
        catch (ArgumentException ex)
        {
            // 参数类问题（输出在源目录内 / 单文件格式多选等）都是可解释的，直接说给用户
            FinalizeProgressOperations(ProgressValue);
            StatusText = ex.Message;
            SetRecordState(record, ProcessingState.Failed, ex.Message);
            FinishProcessing(ExtractionResult.Failed, ex.Message);
            RaiseCompleted(ExtractionResult.Failed, ex.Message);
        }
        catch (Exception ex)
        {
            FinalizeProgressOperations(ProgressValue);
            StatusText = Localization.T($"压缩失败：{ex.Message}");
            SetRecordState(record, ProcessingState.Failed, ex.Message);
            FinishProcessing(ExtractionResult.Failed, StatusText);
            RaiseCompleted(ExtractionResult.Failed, StatusText);
        }
        finally
        {
            _createArchiveRunning = false;
            EndProgressOperations();
            cts.Dispose();

            // 自己建的令牌源才归自己处置；_cts 已被别的流程换掉时不要越权
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
            }

            IsBusy = false;
        }
    }

    /// <summary>
    /// 「仅重试失败」在压缩上的落点。
    ///
    /// 加密压缩（快照记到设置过密码）**不保存密码**，必须重新弹框确认；
    /// 用户取消确认则中止重试，绝不拿空密码产出未加密的压缩包。
    /// </summary>
    private async Task RetryCreateArchiveAsync(
        ProcessingRun run, ProcessingRecord record, CreateSnapshot snapshot)
    {
        string? password = null;

        if (snapshot.HadPassword)
        {
            if (CompressionPasswordProvider is null)
            {
                StatusText = "重试加密压缩需要重新输入密码，请在压缩设置里设置密码后重新开始。";
                return;
            }

            var response = CompressionPasswordProvider.RequestCompressionPassword(
                new CompressionPasswordRequest(IsRetry: true));

            if (!response.Confirmed || string.IsNullOrEmpty(response.Password))
            {
                StatusText = "已取消重试：加密压缩必须重新填写密码，不能以空密码生成普通 ZIP。";
                return;
            }

            password = response.Password;
        }

        ResetFailedForRetry(run);
        await RunCreateArchiveAsync(run, record, snapshot, password);
    }

    // ───────────────────── 压缩进度：节流 + 定稿 ─────────────────────

    /// <summary>开始一段新的进度上报区间（重置节流与定稿标记）。</summary>
    private void BeginProgressOperations()
    {
        Interlocked.Increment(ref _compressionProgressGeneration);
        _progressFinalized = false;
        _lastProgressPercent = -1;
        Interlocked.Exchange(ref _lastProgressDispatchTicks, long.MinValue);
    }

    /// <summary>
    /// 进度回调入口（在压缩库的线程上被高频调用）。
    ///
    /// 先按 100ms 节流，只有通过节流的那一次才排进 UI 调度；
    /// 这样"压缩一个 4GB 文件"不会把几万条 BeginInvoke 塞进消息队列。
    /// </summary>
    private void DispatchThrottledProgress(double percent, int generation)
    {
        if (generation != Volatile.Read(ref _compressionProgressGeneration) || _progressFinalized) return;
        if (!TryEnterProgressThrottle())
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            if (generation == _compressionProgressGeneration) ApplyThrottledProgress(percent);
            return;
        }

        dispatcher.BeginInvoke(() => { if (generation == _compressionProgressGeneration) ApplyThrottledProgress(percent); });
    }

    /// <summary>是否通过节流窗口（同时推进下次允许上报的时间）。</summary>
    private bool TryEnterProgressThrottle()
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastProgressDispatchTicks);
        if (last != long.MinValue && now - last < ProgressThrottleMilliseconds)
        {
            return false;
        }

        Interlocked.Exchange(ref _lastProgressDispatchTicks, now);
        return true;
    }

    /// <summary>在 UI 线程上真正写进度值；定稿之后迟到的一律丢弃。</summary>
    private void ApplyThrottledProgress(double percent)
    {
        if (_progressFinalized)
        {
            return;
        }

        var clamped = double.IsNaN(percent) ? 0 : Math.Clamp(percent, 0, 100);
        ProgressValue = clamped;

        var rounded = (int)Math.Round(clamped);
        if (rounded != _lastProgressPercent)
        {
            _lastProgressPercent = rounded;
            ProgressText = $"{rounded}%";
        }
    }

    /// <summary>
    /// 进度定稿：写入最终值并**封死后续迟到进度**。
    /// 成功传 100，取消 / 失败传当前值（不假装跑满）。
    /// </summary>
    private void FinalizeProgressOperations(double finalPercent)
    {
        _progressFinalized = true;

        var clamped = double.IsNaN(finalPercent) ? 0 : Math.Clamp(finalPercent, 0, 100);
        var rounded = (int)Math.Round(clamped);

        ProgressValue = clamped;
        _lastProgressPercent = rounded;
        ProgressText = $"{rounded}%";
    }

    /// <summary>结束进度上报区间：清掉定稿标记，供下一次压缩重新开始。</summary>
    private void EndProgressOperations()
    {
        _progressFinalized = true;
        _lastProgressPercent = -1;
        Interlocked.Exchange(ref _lastProgressDispatchTicks, long.MinValue);
    }

    private sealed class DirectCompressionProgress(Action<double> callback) : IProgress<double>
    {
        public void Report(double value) => callback(value);
    }

    /// <summary>按源列表推导默认输出路径：与第一个来源同目录、同名的压缩包。</summary>
    private string BuildDefaultDestination()
    {
        var first = SourcePaths.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(first))
        {
            return string.Empty;
        }

        var directory = Path.GetDirectoryName(first);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }

        // 目录用目录名，文件用去扩展名的文件名；多源时用第一个的名字加「等 N 项」
        var baseName = Directory.Exists(first)
            ? new DirectoryInfo(first).Name
            : Path.GetFileNameWithoutExtension(first);

        if (SourcePaths.Count > 1)
        {
            baseName = Localization.T($"{baseName}等{SourcePaths.Count}项");
        }

        return Path.Combine(directory, baseName + (IsSelfExtracting ? ".exe" : ArchiveWriteFormats.Extension(SelectedFormat)));
    }

    // ═══════════════════════════ 转换模式 ═══════════════════════════

    /// <summary>文档转换服务（可注入以便测试）。</summary>
    private readonly IDocumentConverter _converter;

    /// <summary>待转换的文件队列。</summary>
    public ObservableCollection<ConvertItem> ConvertItems { get; } = [];

    /// <summary>自定义输出目录；留空表示输出到各文件所在目录。</summary>
    [ObservableProperty]
    private string? _convertOutputDirectory;

    /// <summary>本机是否存在可用引擎（决定界面是否显示安装指引）。</summary>
    public bool IsConversionAvailable => _converter.IsAvailable;

    /// <summary>可用引擎摘要（如「LibreOffice」）。</summary>
    public string ConversionEngineSummary => _converter.IsAvailable
        ? _converter.CapabilitySummary
        : Localization.Get("当前不可用");

    /// <summary>每个文档的导出格式取决于文件类型和已安装组件。</summary>
    public string ConversionEngineStatusText => _converter.IsAvailable
        ? Localization.T($"转换引擎已就绪：{ConversionEngineSummary}。添加文档后可查看支持的格式。图片请用「图片转换」。")
        : ConversionUnavailableReason;

    public string ConversionUnavailableReason => !_converter.IsAvailable && _converter is DocumentConverter
        ? Localization.Get("请安装 Microsoft Office 桌面版或 LibreOffice，也可手动指定 soffice.exe。")
        : _converter.UnavailableReason;

    /// <summary>
    /// 文档转换的目标格式。
    ///
    /// 默认 PDF —— 这也是唯一两个引擎都支持的目标，保证默认值在任何环境下都可用。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConvertTargetHint))]
    private DocumentTargetFormat _convertTarget = DocumentTargetFormat.Pdf;
    partial void OnConvertTargetChanged(DocumentTargetFormat value)
    {
        foreach (var item in ConvertItems) item.SetTarget(value);
        OnPropertyChanged(nameof(SelectedConvertTarget));
    }
    /// <summary>当前源文件条件下实际可选的目标格式（用户选不到做不到的组合）。</summary>
    public ObservableCollection<DocumentTarget> AvailableConvertTargets { get; private set; } =
        [ConvertItem.LocalizeTarget(DocumentTargets.Get(DocumentTargetFormat.Pdf))];

    /// <summary>目标格式的说明文字。</summary>
    public string ConvertTargetHint => AvailableConvertTargets
        .FirstOrDefault(t => t.Format == ConvertTarget)?.Hint
        ?? Localization.Get(DocumentTargets.Get(ConvertTarget).Hint);

    /// <summary>当前目标的本地化展示项。控件用格式枚举保留切换语言前的选择。</summary>
    public DocumentTarget? SelectedConvertTarget
    {
        get => AvailableConvertTargets.FirstOrDefault(t => t.Format == ConvertTarget);
        set
        {
            if (value is not null && value.Format != ConvertTarget)
            {
                ConvertTarget = value.Format;
            }
        }
    }

    /// <summary>是否有待转换文件。</summary>
    public bool HasConvertItems => ConvertItems.Count > 0;

    /// <summary>队列摘要（含「几个不能转」），供界面提示。</summary>
    public string ConvertSummary
    {
        get
        {
            if (ConvertItems.Count == 0)
            {
                return string.Empty;
            }

            var convertible = ConvertItems.Count(i => i.Plan.CanConvert);
            return convertible == ConvertItems.Count
                ? Localization.T($"共 {ConvertItems.Count} 个文件，可全部转换")
                : Localization.T($"共 {ConvertItems.Count} 个文件，其中 {ConvertItems.Count - convertible} 个当前无法转换");
        }
    }

    /// <summary>
    /// 把文件加入转换队列。
    /// 加入时就把「用哪个引擎、能不能转」算好，界面不必再查一遍。
    /// </summary>
    public void AddConvertFiles(IEnumerable<string> paths)
    {
        var added = false;

        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            if (ConvertItems.Any(existing => string.Equals(
                    existing.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            ConvertItems.Add(ConvertItem.Create(path, _converter));
            added = true;
        }

        if (added)
        {
            NotifyConvertStateChanged();
        }
    }

    /// <summary>移除一个待转换文件。</summary>
    public void RemoveConvertFile(string? path)
    {
        var item = ConvertItems.FirstOrDefault(i => i.SourcePath == path);
        if (item is null || !ConvertItems.Remove(item))
        {
            return;
        }

        NotifyConvertStateChanged();
    }

    /// <summary>清空转换队列。</summary>
    [RelayCommand]
    private void ClearConvertItems()
    {
        if (ConvertItems.Count == 0)
        {
            return;
        }

        ConvertItems.Clear();
        NotifyConvertStateChanged();
    }

    /// <summary>
    /// 重新检测转换引擎并刷新整个队列的可行性。
    ///
    /// 为什么需要这个按钮：用户看到"未检测到引擎"→ 去装上 LibreOffice →
    /// 回到程序，此时必须能立刻用上，而不是被要求"重启一下"。
    /// 引擎探测本身不做缓存（见 LibreOfficeConverterEngine），
    /// 这里只负责把界面上的判断重新算一遍。
    /// </summary>
    [RelayCommand]
    private void RefreshEngines()
    {
        // 逐个刷新而不是重建队列：保住用户已选的文件与顺序
        foreach (var item in ConvertItems)
        {
            item.RefreshPlan(_converter);
        }

        OnPropertyChanged(nameof(IsConversionAvailable));
        OnPropertyChanged(nameof(ConversionEngineSummary));
        OnPropertyChanged(nameof(ConversionEngineStatusText));
        OnPropertyChanged(nameof(ConversionUnavailableReason));
        NotifyConvertStateChanged();

        StatusText = _converter.IsAvailable
            ? Localization.T($"已重新检测：转换引擎 {_converter.CapabilitySummary} 可用。")
            : "仍未检测到可用的转换引擎，请先安装 LibreOffice。";
    }

    private void NotifyConvertStateChanged()
    {
        RefreshAvailableConvertTargets();
        foreach (var item in ConvertItems) item.SetTarget(ConvertTarget);

        OnPropertyChanged(nameof(HasConvertItems));
        OnPropertyChanged(nameof(ConvertSummary));
        ConvertFilesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 按队列里的源文件重算可选目标格式。
    ///
    /// 取所有待转换文件都支持的目标交集 —— 用户选了混合类型（.docx + .xlsx）时，
    /// 只有 PDF 这类公共目标才可选。否则会让"部分文件必然失败"。
    /// </summary>
    private void RefreshAvailableConvertTargets()
    {
        var previous = ConvertTarget;
        AvailableConvertTargets.Clear();

        if (ConvertItems.Count == 0)
        {
            ConvertTarget = DocumentTargetFormat.Pdf;
            AvailableConvertTargets.Add(ConvertItem.LocalizeTarget(DocumentTargets.Get(DocumentTargetFormat.Pdf)));
            OnPropertyChanged(nameof(AvailableConvertTargets));
            OnPropertyChanged(nameof(ConvertTarget));
            OnPropertyChanged(nameof(SelectedConvertTarget));
            OnPropertyChanged(nameof(ConvertTargetHint));
            return;
        }

        var perFile = ConvertItems
            .Where(i => i.Plan.CanConvert)
            .Select(i => ConvertItem.AvailableTargets(_converter, i.SourcePath))
            .Where(list => list.Count > 0)
            .ToList();

        if (perFile.Count == 0)
        {
            AvailableConvertTargets.Add(ConvertItem.LocalizeTarget(DocumentTargets.Get(DocumentTargetFormat.Pdf)));
            ConvertTarget = DocumentTargetFormat.Pdf;
            OnPropertyChanged(nameof(AvailableConvertTargets));
            OnPropertyChanged(nameof(ConvertTarget));
            OnPropertyChanged(nameof(SelectedConvertTarget));
            OnPropertyChanged(nameof(ConvertTargetHint));
            return;
        }

        // 交集：保留第一个文件的目标，再逐次与其余文件求交
        var intersection = perFile[0].ToList();
        foreach (var others in perFile.Skip(1))
        {
            intersection = intersection
                .Where(t => others.Any(o => o.Format == t.Format))
                .ToList();
        }

        foreach (var target in intersection)
        {
            AvailableConvertTargets.Add(target);
        }

        if (AvailableConvertTargets.Count == 0)
        {
            AvailableConvertTargets.Add(ConvertItem.LocalizeTarget(DocumentTargets.Get(DocumentTargetFormat.Pdf)));
        }

        // 原来的选择在新清单里没有了就回退到第一个，避免绑定指向不存在的项
        if (!AvailableConvertTargets.Any(t => t.Format == previous))
        {
            ConvertTarget = AvailableConvertTargets[0].Format;
        }

        OnPropertyChanged(nameof(AvailableConvertTargets));
        OnPropertyChanged(nameof(ConvertTarget));
        OnPropertyChanged(nameof(SelectedConvertTarget));
        OnPropertyChanged(nameof(ConvertTargetHint));
    }

    private bool CanConvertFiles()
        => !IsBusy && ConvertItems.Any(i => i.Plan.CanConvert);

    /// <summary>“开始转换”命令。</summary>
    [RelayCommand(CanExecute = nameof(CanConvertFiles))]
    private Task ConvertFilesAsync() => ConvertFilesCoreAsync();

    /// <summary>
    /// 转换核心流程：逐个转换，进度按已完成文件数上报。
    ///
    /// 与解压/压缩不同，这里**不因单个文件失败就中止整批**：
    /// 用户一次丢 20 个文件进来，因为其中 1 个损坏就全不转，体验很差。
    /// 每个文件独立成败，最后汇总报告。
    /// </summary>
    /// <summary>
    /// 一次文档转换的参数快照。
    ///
    /// 目标格式、输出目录与待转文件清单在这里固定下来；
    /// 用户之后改了设置或清空了队列，「仅重试失败」仍按这份快照执行。
    /// </summary>
    private sealed record ConvertSnapshot(
        DocumentTargetFormat Target,
        string? OutputDirectory,
        IReadOnlyList<ConvertItem> Items);

    private async Task ConvertFilesCoreAsync()
    {

        var pending = ConvertItems.Where(i => i.Plan.CanConvert).ToList();
        if (pending.Count == 0)
        {
            StatusText = "没有可转换的文件。";
            return;
        }

        var snapshot = new ConvertSnapshot(ConvertTarget, ConvertOutputDirectory, pending);

        var run = BeginProcessing(ProcessingOperation.ConvertDocument, "文档转换");
        foreach (var item in pending)
        {
            run.Track(
                item,
                item.SourcePath,
                BuildConvertDestination(item.SourcePath, snapshot.Target, snapshot.OutputDirectory),
                item.FileName);
        }

        run.RetryFailed = () => RetryConvertFilesAsync(run, snapshot);
        PublishProcessing(run);

        await RunConvertFilesAsync(run, snapshot, pending);
    }

    /// <summary>「仅重试失败」在文档转换上的落点：只重跑失败文件，其余记录一概不动。</summary>
    private async Task RetryConvertFilesAsync(ProcessingRun run, ConvertSnapshot snapshot)
    {
        var failed = run.Records
            .Where(static r => r.State == ProcessingState.Failed)
            .Select(static r => r.Tag)
            .OfType<ConvertItem>()
            .ToList();

        if (failed.Count == 0)
        {
            return;
        }

        ResetFailedForRetry(run);
        await RunConvertFilesAsync(run, snapshot, failed);
    }

    /// <summary>
    /// 转换主循环：逐个转换，进度按已完成文件数上报。
    ///
    /// 与解压/压缩不同，这里**不因单个文件失败就中止整批**：
    /// 用户一次丢 20 个文件进来，因为其中 1 个损坏就全不转，体验很差。
    /// 每个文件独立成败，最后汇总报告。
    /// 只处理调用方给的 <paramref name="pending"/>（整批可转项，或重试时的失败项）。
    /// </summary>
    private async Task RunConvertFilesAsync(
        ProcessingRun run, ConvertSnapshot snapshot, IReadOnlyList<ConvertItem> pending)
    {
        IsBusy = true;
        ProgressValue = 0;
        ProgressText = "0%";
        _cts = new CancellationTokenSource();

        var succeeded = new List<string>();
        var failed = new List<(string File, string Reason)>();
        var skipped = new List<string>();
        var cancelledByConflict = false;

        try
        {
            for (var i = 0; i < pending.Count; i++)
            {
                _cts.Token.ThrowIfCancellationRequested();

                var item = pending[i];
                var record = run.For(item);
                var destination = BuildConvertDestination(
                    item.SourcePath, snapshot.Target, snapshot.OutputDirectory);
                SetRecordState(record, ProcessingState.Running, $"正在转换 → {destination}");

                // 写入前确认：输出文件已存在时先问，默认取消。
                // 跳过 / 取消都在调用转换之前收尾，绝不产生写入。
                try
                {
                    var approval = await Task.Run(() => OutputApproval.Capture([destination], _cts.Token), _cts.Token);
                    if (approval.Contains(destination))
                    {
                        var conflict = ResolveOutputConflict(
                            destination, OutputConflictKind.ExistingFile, "转换");

                        if (conflict == OutputConflictDecision.Skip)
                        {
                            skipped.Add(Path.GetFileName(item.SourcePath));
                            SetRecordState(record, ProcessingState.Skipped, "输出文件已存在，未覆盖");

                            var skipPercent = (i + 1) * 100.0 / pending.Count;
                            ProgressValue = skipPercent;
                            ProgressText = $"{skipPercent:F0}%";
                            continue;
                        }

                        if (conflict == OutputConflictDecision.Cancel)
                        {
                            SetRecordState(record, ProcessingState.Cancelled, "未处理（已取消）");
                            cancelledByConflict = true;
                            break;
                        }
                    }

                    await _converter.ConvertAsync(
                        new ConvertOptions(item.SourcePath, destination) { ApprovedOutputs = approval }, _cts.Token);
                    succeeded.Add(Path.GetFileName(item.SourcePath));
                    SetRecordState(record, ProcessingState.Success, $"已转换到 {destination}", destination);
                }
                catch (OperationCanceledException)
                {
                    throw;   // 用户取消：交给外层统一处理
                }
                catch (Exception ex)
                {
                    // 单个文件失败只记下来，继续处理其余文件
                    failed.Add((Path.GetFileName(item.SourcePath), ex.Message));
                    SetRecordState(record, ProcessingState.Failed, ex.Message);
                }

                var percent = (i + 1) * 100.0 / pending.Count;
                ProgressValue = percent;
                ProgressText = $"{percent:F0}%";
                StatusText = Localization.T($"正在转换（{i + 1}/{pending.Count}）：{Path.GetFileName(item.SourcePath)}");
            }

            if (cancelledByConflict)
            {
                var processed = succeeded.Count + failed.Count + skipped.Count;
                StatusText = Localization.T($"已取消转换：已处理 {processed}/{pending.Count} 个文件，其余未处理。");
                FinishProcessing(ExtractionResult.Cancelled, StatusText);
                RaiseCompleted(ExtractionResult.Cancelled, StatusText);
                return;
            }

            ReportConvertOutcome(succeeded, failed, skipped, snapshot.Target);
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消转换。";
            FinishProcessing(ExtractionResult.Cancelled, "转换已取消。");
            RaiseCompleted(ExtractionResult.Cancelled, "转换已取消。");
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>汇总转换结果：全成功 / 有跳过 / 有失败，分别给出准确文案。</summary>
    private void ReportConvertOutcome(
        List<string> succeeded,
        List<(string File, string Reason)> failed,
        List<string> skipped,
        DocumentTargetFormat target)
    {
        if (failed.Count == 0 && skipped.Count == 0)
        {
            var message = Localization.T($"已转换 {succeeded.Count} 个文件为 {Localization.Get(DocumentTargets.DisplayName(target))}")
                          + $"（{ConvertResult.EngineName(_converter.ActiveEngine)}）。";
            StatusText = message;
            FinishProcessing(ExtractionResult.Success, message);
            RaiseCompleted(ExtractionResult.Success, message);
            return;
        }

        var lines = new List<string>();
        if (succeeded.Count > 0)
        {
            lines.Add(Localization.T($"成功 {succeeded.Count} 个。"));
        }

        if (skipped.Count > 0)
        {
            lines.Add(Localization.T($"跳过 {skipped.Count} 个（输出文件已存在，未覆盖）："));
            lines.AddRange(skipped.Take(5).Select(f => $"· {f}"));
            if (skipped.Count > 5)
            {
                lines.Add(Localization.T($"…另有 {skipped.Count - 5} 个跳过。"));
            }
        }

        if (failed.Count > 0)
        {
            lines.Add(Localization.T($"失败 {failed.Count} 个："));
            lines.AddRange(failed.Take(5).Select(f => $"· {f.File}：{f.Reason}"));
            if (failed.Count > 5)
            {
                lines.Add(Localization.T($"…另有 {failed.Count - 5} 个失败。"));
            }
        }

        StatusText = failed.Count > 0
            ? Localization.T($"转换完成（成功 {succeeded.Count}，失败 {failed.Count}）。")
            : Localization.T($"转换完成（成功 {succeeded.Count}，跳过 {skipped.Count}）。");

        // 一个都没成功、只有跳过时结果用 Skipped（确实没写入任何文件）
        var result = failed.Count > 0
            ? ExtractionResult.Failed
            : succeeded.Count == 0
                ? ExtractionResult.Skipped
                : ExtractionResult.Success;

        FinishProcessing(result, string.Join("\n", lines));
        RaiseCompleted(result, string.Join("\n", lines));
    }

    /// <summary>推导单个文件的输出路径（用快照里的目标格式与输出目录）。</summary>
    private static string BuildConvertDestination(
        string sourcePath, DocumentTargetFormat target, string? outputDirectory)
    {
        var directory = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.GetDirectoryName(sourcePath) ?? Environment.CurrentDirectory
            : outputDirectory;

        return Path.Combine(
            directory,
            Path.GetFileNameWithoutExtension(sourcePath) + DocumentTargets.Extension(target));
    }

    // ═══════════════════════════ 图片转换模式 ═══════════════════════════

    /// <summary>图片转换服务（本机自带能力，无外部依赖）。</summary>
    private readonly IImageConverter _imageConverter;

    /// <summary>待转换的图片队列。</summary>
    public ObservableCollection<ImageItem> ImageItems { get; } = [];

    /// <summary>图片输出目录；留空表示输出到各图片所在目录。</summary>
    [ObservableProperty]
    private string? _imageOutputDirectory;

    /// <summary>目标格式。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImageFormatSummary))]
    [NotifyPropertyChangedFor(nameof(IsQualityRelevant))]
    [NotifyPropertyChangedFor(nameof(ImageQualityLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedImageFormatOption))]
    private ImageTargetFormat _selectedImageFormat = ImageTargetFormat.Jpeg;

    /// <summary>JPEG 质量（1-100）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImageQualityLabel))]
    private int _imageQuality = 90;

    /// <summary>选中的图片格式包装项（供 ComboBox.SelectedItem 绑定）。</summary>
    public EnumOption<ImageTargetFormat>? SelectedImageFormatOption
    {
        get => AvailableImageFormats.FirstOrDefault(o => o.Value == SelectedImageFormat);
        set
        {
            if (value is not null && value.Value != SelectedImageFormat)
            {
                SelectedImageFormat = value.Value;
            }
        }
    }

    /// <summary>选中的压缩格式包装项。</summary>
    public EnumOption<ArchiveWriteFormat>? SelectedFormatOption
    {
        get => AvailableFormats.FirstOrDefault(o => o.Value == SelectedFormat);
        set
        {
            if (value is not null && value.Value != SelectedFormat)
            {
                SelectedFormat = value.Value;
            }
        }
    }

    /// <summary>选中的压缩级别包装项。</summary>
    public EnumOption<ArchiveCompressionLevel>? SelectedLevelOption
    {
        get => AvailableLevels.FirstOrDefault(o => o.Value == SelectedLevel);
        set
        {
            if (value is not null && value.Value != SelectedLevel)
            {
                SelectedLevel = value.Value;
            }
        }
    }

    /// <summary>选中的分卷大小包装项。</summary>
    public EnumOption<ArchiveVolumeSize>? SelectedVolumeSizeOption
    {
        get => AvailableVolumeSizes.FirstOrDefault(o => o.Value == SelectedVolumeSize);
        set
        {
            if (value is not null && value.Value != SelectedVolumeSize)
            {
                SelectedVolumeSize = value.Value;
            }
        }
    }

    /// <summary>是否启用尺寸限制。</summary>
    [ObservableProperty]
    private bool _limitImageSize;

    /// <summary>最大宽度（像素）。</summary>
    [ObservableProperty]
    private int? _imageMaxWidth = 1920;

    /// <summary>最大高度（像素）。</summary>
    [ObservableProperty]
    private int? _imageMaxHeight = 1080;

    /// <summary>可选图片目标格式（同样包装成 EnumOption）。</summary>
    public IReadOnlyList<EnumOption<ImageTargetFormat>> AvailableImageFormats =>
        ImageFormats.All
            .Select(f => new EnumOption<ImageTargetFormat>(f, Localization.Get(ImageFormats.DisplayName(f))))
            .ToList();

    /// <summary>质量滑块是否有意义（只有 JPEG 是有损可调的）。</summary>
    public bool IsQualityRelevant => ImageFormats.IsLossy(SelectedImageFormat);

    /// <summary>质量数值标签。</summary>
    public string ImageQualityLabel => Localization.T($"质量 {ImageQuality}");

    /// <summary>当前格式的说明文字，含透明通道提醒。</summary>
    public string ImageFormatSummary
    {
        get
        {
            var format = SelectedImageFormat;

            if (format == ImageTargetFormat.Pdf)
            {
                return Localization.Get("把每张图片转成一页 PDF；多张图片会按列表顺序合成一个文件。");
            }

            if (!ImageFormats.SupportsTransparency(format))
            {
                return Localization.T($"{Localization.Get(ImageFormats.DisplayName(format))} 不支持透明通道，透明区域会变成白色。");
            }

            return ImageFormats.IsLossy(format)
                ? Localization.Get("有损压缩，质量越低文件越小；照片类图片建议 80-90。")
                : Localization.Get(ImageFormats.DisplayName(format));
        }
    }

    /// <summary>是否有待转换图片。</summary>
    public bool HasImageItems => ImageItems.Count > 0;

    /// <summary>图片队列摘要。</summary>
    public string ImageSummary
    {
        get
        {
            if (ImageItems.Count == 0)
            {
                return string.Empty;
            }

            long totalBytes = 0;
            foreach (var item in ImageItems)
            {
                try
                {
                    totalBytes += new FileInfo(item.SourcePath).Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 统计失败不影响显示
                }
            }

            return Localization.T($"共 {ImageItems.Count} 张 · 合计 {FormatSize(totalBytes)}");
        }
    }

    /// <summary>把图片加入转换队列。</summary>
    public void AddImageFiles(IEnumerable<string> paths)
    {
        var added = false;

        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            if (ImageItems.Any(existing => string.Equals(
                    existing.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // 对话框已按扩展名过滤，这里是二次防线
            if (!_imageConverter.CanRead(path))
            {
                continue;
            }

            ImageItems.Add(new ImageItem(path));
            added = true;
        }

        if (added)
        {
            NotifyImageStateChanged();
        }
    }

    /// <summary>移除一张待转换图片。</summary>
    public void RemoveImageFile(string? path)
    {
        var item = ImageItems.FirstOrDefault(i => i.SourcePath == path);
        if (item is null || !ImageItems.Remove(item))
        {
            return;
        }

        NotifyImageStateChanged();
    }

    /// <summary>清空图片队列。</summary>
    [RelayCommand]
    private void ClearImageItems()
    {
        if (ImageItems.Count == 0)
        {
            return;
        }

        ImageItems.Clear();
        NotifyImageStateChanged();
    }

    private void NotifyImageStateChanged()
    {
        OnPropertyChanged(nameof(HasImageItems));
        OnPropertyChanged(nameof(ImageSummary));
        ConvertImagesCommand.NotifyCanExecuteChanged();
    }

    private bool CanConvertImages() => !IsBusy && ImageItems.Count > 0;

    /// <summary>“开始转换”命令（图片模式）。</summary>
    [RelayCommand(CanExecute = nameof(CanConvertImages))]
    private Task ConvertImagesAsync() => ConvertImagesCoreAsync();

    /// <summary>
    /// 图片转换核心流程。
    ///
    /// 与文档转换一样逐个处理、单个失败不中止整批。
    /// 但多一个"合并为 PDF"的分支：选了 PDF 且有多张图时压成一个文件，
    /// 而不是产出 N 个单页 PDF —— 那几乎不会是用户想要的。
    /// </summary>
    /// <summary>
    /// 一次图片转换的参数快照。
    ///
    /// 目标格式、质量、尺寸限制、输出目录与图片清单在这里固定；
    /// 「仅重试失败」用这份快照，改设置 / 清空队列都不会影响重试结果。
    /// </summary>
    private sealed record ImageSnapshot(
        ImageTargetFormat Format,
        int Quality,
        bool LimitSize,
        int? MaxWidth,
        int? MaxHeight,
        string? OutputDirectory,
        IReadOnlyList<ImageItem> Items)
    {
        /// <summary>是否走"多张合并成一个 PDF"的整体任务分支。</summary>
        public bool MergePdf => Format == ImageTargetFormat.Pdf && Items.Count > 1;
    }

    private async Task ConvertImagesCoreAsync()
    {

        var snapshot = new ImageSnapshot(
            SelectedImageFormat,
            ImageQuality,
            LimitImageSize,
            ImageMaxWidth,
            ImageMaxHeight,
            ImageOutputDirectory,
            ImageItems.ToArray());

        var run = BeginProcessing(ProcessingOperation.ConvertImage, "图片转换");

        if (snapshot.MergePdf)
        {
            // 合并 PDF 是**一个整体任务**：只建一条记录，重试也整体重做，不能拆成逐张。
            var destination = BuildImageDestination(
                snapshot.Items[0].SourcePath, "_合并", snapshot.Format, snapshot.OutputDirectory);
            run.Track(
                "merge",
                $"{snapshot.Items.Count} 张图片",
                destination,
                $"合并 {snapshot.Items.Count} 张为 PDF");
        }
        else
        {
            foreach (var item in snapshot.Items)
            {
                run.Track(
                    item,
                    item.SourcePath,
                    BuildImageDestination(
                        item.SourcePath, string.Empty, snapshot.Format, snapshot.OutputDirectory),
                    item.FileName);
            }
        }

        run.RetryFailed = () => RetryConvertImagesAsync(run, snapshot);
        PublishProcessing(run);

        await RunImageBatchAsync(run, snapshot, snapshot.Items);
    }

    /// <summary>「仅重试失败」在图片转换上的落点。</summary>
    private async Task RetryConvertImagesAsync(ProcessingRun run, ImageSnapshot snapshot)
    {
        if (!run.Records.Any(static r => r.State == ProcessingState.Failed))
        {
            return;
        }

        // 合并 PDF 不能拆成逐张：整体任务整体重试。
        var items = snapshot.MergePdf
            ? snapshot.Items
            : run.Records
                .Where(static r => r.State == ProcessingState.Failed)
                .Select(static r => r.Tag)
                .OfType<ImageItem>()
                .ToArray();

        if (items.Count == 0)
        {
            return;
        }

        ResetFailedForRetry(run);
        await RunImageBatchAsync(run, snapshot, items);
    }

    /// <summary>图片转换主循环：合并 PDF 或逐张转换，外层共用同一套取消 / 收尾。</summary>
    private async Task RunImageBatchAsync(
        ProcessingRun run, ImageSnapshot snapshot, IReadOnlyList<ImageItem> items)
    {
        IsBusy = true;
        ProgressValue = 0;
        ProgressText = "0%";
        _cts = new CancellationTokenSource();

        try
        {
            var succeeded = new List<string>();
            var failed = new List<(string File, string Reason)>();
            var skipped = new List<string>();

            var cancelledByConflict = snapshot.MergePdf
                ? await RunImageMergeAsync(run, snapshot, succeeded, failed, skipped)
                : await RunImageIndividualAsync(run, snapshot, items, succeeded, failed, skipped);

            if (cancelledByConflict)
            {
                var processed = succeeded.Count + failed.Count + skipped.Count;
                StatusText = Localization.T($"已取消转换：已处理 {processed} 项，其余未处理。");
                FinishProcessing(ExtractionResult.Cancelled, StatusText);
                RaiseCompleted(ExtractionResult.Cancelled, StatusText);
                return;
            }

            ReportImageOutcome(succeeded, failed, skipped, snapshot.Format);
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消转换。";
            FinishProcessing(ExtractionResult.Cancelled, "图片转换已取消。");
            RaiseCompleted(ExtractionResult.Cancelled, "图片转换已取消。");
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>
    /// 合并 PDF 分支：整体任务，只有一个输出文件，失败 / 重试都按整体处理。
    /// </summary>
    /// <returns>用户在处理中途选择"取消"时返回 <see langword="true"/>。</returns>
    private async Task<bool> RunImageMergeAsync(
        ProcessingRun run,
        ImageSnapshot snapshot,
        List<string> succeeded,
        List<(string File, string Reason)> failed,
        List<string> skipped)
    {
        var record = run.Records[0];
        var sources = snapshot.Items.Select(static i => i.SourcePath).ToList();
        var destination = BuildImageDestination(
            sources[0], "_合并", snapshot.Format, snapshot.OutputDirectory);

        SetRecordState(record, ProcessingState.Running, $"正在合成 PDF → {destination}");

        // 写入前确认：输出文件已存在时先问，默认取消。
        try
        {
            var token = _cts!.Token;
            var approval = await Task.Run(() => OutputApproval.Capture([destination], token), token);
            var conflict = approval.Contains(destination)
                ? ResolveOutputConflict(destination, OutputConflictKind.ExistingFile, "转换")
                : OutputConflictDecision.Replace;

            if (conflict == OutputConflictDecision.Skip)
            {
                skipped.Add(Path.GetFileName(destination));
                SetRecordState(record, ProcessingState.Skipped, "输出文件已存在，未覆盖");
                return false;
            }

            if (conflict == OutputConflictDecision.Cancel)
            {
                SetRecordState(record, ProcessingState.Cancelled, "未处理（已取消）");
                return true;
            }

            StatusText = Localization.T($"正在把 {sources.Count} 张图片合成 PDF…");
            ProgressText = "50%";

            var result = await Task.Run(
                () => _imageConverter.MergeToPdf(sources, destination, token, approval), token);

            ProgressValue = 100;
            ProgressText = "100%";
            succeeded.Add(result.Describe());
            StatusText = result.Describe();
            SetRecordState(record, ProcessingState.Success, result.Describe(), destination);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 整体任务失败：记下完整原因，重试时整体重做（不能拆成逐张）
            failed.Add((Path.GetFileName(destination), ex.Message));
            SetRecordState(record, ProcessingState.Failed, ex.Message);
        }

        return false;
    }

    /// <summary>
    /// 逐张转换图片。只处理调用方给的 <paramref name="items"/>（整批，或重试时的失败项）。
    /// </summary>
    /// <returns>用户在处理中途选择"取消"时返回 <see langword="true"/>。</returns>
    private async Task<bool> RunImageIndividualAsync(
        ProcessingRun run,
        ImageSnapshot snapshot,
        IReadOnlyList<ImageItem> items,
        List<string> succeeded,
        List<(string File, string Reason)> failed,
        List<string> skipped)
    {
        var token = _cts!.Token;

        for (var i = 0; i < items.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            var item = items[i];
            var record = run.For(item);
            var destination = BuildImageDestination(
                item.SourcePath, string.Empty, snapshot.Format, snapshot.OutputDirectory);
            SetRecordState(record, ProcessingState.Running, $"正在转换 → {destination}");

            // 写入前确认：输出文件已存在时先问，默认取消。
            // 跳过 / 取消都在调用转换之前收尾，绝不产生写入。
            try
            {
                var approval = await Task.Run(() => OutputApproval.Capture([destination], token), token);
                if (approval.Contains(destination))
                {
                    var conflict = ResolveOutputConflict(
                        destination, OutputConflictKind.ExistingFile, "转换");

                    if (conflict == OutputConflictDecision.Skip)
                    {
                        skipped.Add(item.FileName);
                        SetRecordState(record, ProcessingState.Skipped, "输出文件已存在，未覆盖");

                        var skipPercent = (i + 1) * 100.0 / items.Count;
                        ProgressValue = skipPercent;
                        ProgressText = $"{skipPercent:F0}%";
                        continue;
                    }

                    if (conflict == OutputConflictDecision.Cancel)
                    {
                        SetRecordState(record, ProcessingState.Cancelled, "未处理（已取消）");
                        return true;
                    }
                }

                var options = new ImageConvertOptions(
                    item.SourcePath,
                    destination,
                    snapshot.Format,
                    snapshot.Quality,
                    snapshot.LimitSize ? snapshot.MaxWidth : null,
                    snapshot.LimitSize ? snapshot.MaxHeight : null)
                {
                    ApprovedOutputs = approval
                };

                var result = await Task.Run(() => _imageConverter.Convert(options, token), token);
                succeeded.Add(result.Describe());
                SetRecordState(record, ProcessingState.Success, result.Describe(), destination);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 单张失败只记录，继续处理其余图片
                failed.Add((Path.GetFileName(item.SourcePath), ex.Message));
                SetRecordState(record, ProcessingState.Failed, ex.Message);
            }

            var percent = (i + 1) * 100.0 / items.Count;
            ProgressValue = percent;
            ProgressText = $"{percent:F0}%";
            StatusText = Localization.T($"正在转换（{i + 1}/{items.Count}）：{Path.GetFileName(item.SourcePath)}");
        }

        return false;
    }

    /// <summary>汇总图片转换结果：全成功 / 有跳过 / 有失败，分别给出准确文案。</summary>
    private void ReportImageOutcome(
        List<string> succeeded,
        List<(string File, string Reason)> failed,
        List<string> skipped,
        ImageTargetFormat format)
    {
        if (failed.Count == 0 && skipped.Count == 0)
        {
            // 单张时直接给详细摘要（尺寸与体积变化）；多张时给汇总
            var message = succeeded.Count == 1
                ? succeeded[0]
                : Localization.T($"已转换 {succeeded.Count} 张图片为 {Localization.Get(ImageFormats.DisplayName(format))}。");

            StatusText = message;
            FinishProcessing(ExtractionResult.Success, message);
            RaiseCompleted(ExtractionResult.Success, message);
            return;
        }

        var lines = new List<string>();
        if (succeeded.Count > 0)
        {
            lines.Add(Localization.T($"成功 {succeeded.Count} 张。"));
        }

        if (skipped.Count > 0)
        {
            lines.Add(Localization.T($"跳过 {skipped.Count} 张（输出文件已存在，未覆盖）："));
            lines.AddRange(skipped.Take(5).Select(f => $"· {f}"));
            if (skipped.Count > 5)
            {
                lines.Add(Localization.T($"…另有 {skipped.Count - 5} 张跳过。"));
            }
        }

        if (failed.Count > 0)
        {
            lines.Add(Localization.T($"失败 {failed.Count} 张："));
            lines.AddRange(failed.Take(5).Select(f => $"· {f.File}：{f.Reason}"));
            if (failed.Count > 5)
            {
                lines.Add(Localization.T($"…另有 {failed.Count - 5} 张失败。"));
            }
        }

        StatusText = failed.Count > 0
            ? Localization.T($"转换完成（成功 {succeeded.Count}，失败 {failed.Count}）。")
            : Localization.T($"转换完成（成功 {succeeded.Count}，跳过 {skipped.Count}）。");

        // 一张都没成功、只有跳过时结果用 Skipped（确实没写入任何文件）
        var result = failed.Count > 0
            ? ExtractionResult.Failed
            : succeeded.Count == 0
                ? ExtractionResult.Skipped
                : ExtractionResult.Success;

        FinishProcessing(result, string.Join("\n", lines));
        RaiseCompleted(result, string.Join("\n", lines));
    }

    /// <summary>推导输出路径：默认与源图同目录、同名 + 目标扩展名（用快照参数）。</summary>
    private static string BuildImageDestination(
        string sourcePath, string suffix, ImageTargetFormat format, string? outputDirectory)
    {
        var directory = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.GetDirectoryName(sourcePath) ?? Environment.CurrentDirectory
            : outputDirectory;

        var name = Path.GetFileNameWithoutExtension(sourcePath) + suffix
                   + ImageFormats.Extension(format);

        return Path.Combine(directory, name);
    }

    private void RaiseCompleted(ExtractionResult result, string message)
        => ExtractionCompleted?.Invoke(this, new(result, message));

    private static string BuildOutputDirectory(string archivePath)
        => Path.Combine(
            Path.GetDirectoryName(archivePath)
                ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            ArchiveInput.GetArchiveBaseName(archivePath) + "_解压后");

    /// <summary>
    /// 打开压缩包后自动填默认输出目录（「包名_解压后」）。
    ///
    /// 刻意走这个方法而不是直接赋值：它把这一个值标记成"应用填的默认值"，
    /// 于是默认目录不存在时仍按既有逻辑自动创建，**不**触发"未找到对应文件夹"提醒
    /// （区分用户显式输入目录与默认输出，见 <see cref="ConfirmOutputDirectoryAsync"/>）。
    ///
    /// 声明为 internal 而非 private：测试直接调用这一个真实入口来验证"默认目录不打扰用户"，
    /// 而不必在无 Dispatcher 的测试宿主里走 <c>LoadFilesAsync</c>（那条路会碰 CollectionView 的线程限制）。
    /// </summary>
    internal void SetAutoDefaultOutputDirectory(string archivePath)
    {
        OutputDirectory = BuildOutputDirectory(archivePath);
        _outputDirectoryIsAutoDefault = true;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F1} KB",
        _ => $"{bytes} B"
    };
}
