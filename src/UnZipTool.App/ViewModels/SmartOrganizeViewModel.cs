using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using UnZipTool.Core.Models;
using UnZipTool.Core.Organizing;

namespace UnZipTool.App.ViewModels;

/// <summary>
/// 预览表的一行（纯展示数据）。
///
/// 文案在生成行的时候就已本地化：这个窗口是模态的，
/// 不需要在语言切换时重算，也就不必给每一列都做属性通知。
/// </summary>
/// <param name="EntryName">包内条目名。</param>
/// <param name="SizeText">大小（人类可读）。</param>
/// <param name="CategoryText">分类。</param>
/// <param name="BasisText">依据（如「扩展名 .jpg」）。</param>
/// <param name="TargetText">建议位置；类型不确定时为「保持原处」。</param>
public sealed record SmartOrganizeRow(
    string EntryName,
    string SizeText,
    string CategoryText,
    string BasisText,
    string TargetText);

/// <summary>建议面板的一行（文案已本地化，<paramref name="IsCaution"/> 决定是否用警示色）。</summary>
/// <param name="Text">整句建议。</param>
/// <param name="IsCaution">是否需要用户留意。</param>
public sealed record FileAssistantTipRow(string Text, bool IsCaution);

/// <summary>
/// 文件助手（原「智能整理」）的视图模型。
///
/// ## 它只做三件事
///
/// 1. 把条目交给 <see cref="SmartOrganizePlanner"/> 用**内置规则**算出计划；
/// 2. 把计划铺成表格，并把 <see cref="FileAssistantRecommendations"/> 的建议显示出来；
/// 3. 用户确认后，把计划交给 <see cref="SmartOrganizeExecutor"/> 执行 ——
///    执行器自己会拒绝一切不安全的计划，界面上的 <see cref="IsMovable"/> 只是"给不给按钮"，
///    不是安全边界。
///
/// ## 完全离线
///
/// 这里不联网、不调用任何模型：分类只来自内置规则，建议只来自
/// <see cref="FileAssistantRecommendations"/> 的确定性判断。
/// 拿不到的事实（例如磁盘可用空间）宁可不显示，也不猜。
/// </summary>
public sealed partial class SmartOrganizeViewModel : ObservableObject
{
    private readonly IReadOnlyList<ArchiveEntryInfo> _entries;
    private readonly string? _archivePath;
    private readonly string? _rootDirectory;
    private readonly string? _destinationDirectory;
    private readonly bool _rootIsFresh;
    private readonly Func<OrganizeCategory, string> _folderName;
    private readonly SmartOrganizePlanner _planner;
    private readonly SmartOrganizeExecutor _executor;

    private SmartOrganizePlan? _plan;
    private SmartOrganizeUndoJournal? _undoJournal;
    public bool HasUndo => _undoJournal is { RemainingCount: > 0 };
    public bool CanUndo => HasUndo && !IsBusy;
    public bool CanApply => IsMovable && !IsBusy && !HasUndo;

    /// <summary>构造函数。</summary>
    /// <param name="entries">当前压缩包的条目。</param>
    /// <param name="archivePath">压缩包路径（用于显示与体积提示，不读内容）。</param>
    /// <param name="rootDirectory">本次解压到的目录；未解压时为 <see langword="null"/>。</param>
    /// <param name="rootIsFresh">解压目录是否为本次刚新建（决定是否允许移动）。</param>
    /// <param name="folderName">分类 → 文件夹名（默认跟随界面语言）。</param>
    public SmartOrganizeViewModel(
        IReadOnlyList<ArchiveEntryInfo> entries,
        string? archivePath = null,
        string? rootDirectory = null,
        bool rootIsFresh = true,
        Func<OrganizeCategory, string>? folderName = null,
        string? destinationDirectory = null)
    {
        _entries = entries ?? throw new ArgumentNullException(nameof(entries));
        _archivePath = archivePath;
        _rootDirectory = rootDirectory;
        _destinationDirectory = destinationDirectory ?? rootDirectory;
        _rootIsFresh = rootIsFresh && !string.IsNullOrWhiteSpace(rootDirectory);
        _folderName = folderName ?? (category => Localization.Get(OrganizeCategories.DefaultFolderName(category)));

        ArchiveFileName = string.IsNullOrWhiteSpace(archivePath)
            ? string.Empty
            : Path.GetFileName(archivePath);
        RootText = string.IsNullOrWhiteSpace(rootDirectory) ? string.Empty : rootDirectory;

        _planner = new SmartOrganizePlanner(_folderName);
        _executor = new SmartOrganizeExecutor(_folderName);
    }

    /// <summary>压缩包文件名（显示用）。</summary>
    public string ArchiveFileName { get; }

    /// <summary>本次解压到的目录（显示用；未解压时为空）。</summary>
    public string RootText { get; }

    /// <summary>预览表。</summary>
    public ObservableCollection<SmartOrganizeRow> Rows { get; } = [];

    /// <summary>建议面板。</summary>
    public ObservableCollection<FileAssistantTipRow> Tips { get; } = [];

    /// <summary>是否有条目可显示。</summary>
    public bool HasRows => Rows.Count > 0;

    /// <summary>计划是否允许移动（只是按钮可用性；真正的安全判定在执行器里）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    private bool _isMovable;

    /// <summary>横幅标题：「可以整理」或「只预览」。</summary>
    [ObservableProperty]
    private string _bannerText = string.Empty;

    /// <summary>只预览时的具体原因（含举例）；可整理时为空。</summary>
    [ObservableProperty]
    private string _reasonText = string.Empty;

    /// <summary>条目统计。</summary>
    [ObservableProperty]
    private string _summaryText = string.Empty;

    /// <summary>是否正在算计划 / 执行整理。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    private bool _isBusy;

    /// <summary>执行结果说明。</summary>
    [ObservableProperty]
    private string _resultText = string.Empty;

    /// <summary>是否有执行结果可显示。</summary>
    [ObservableProperty]
    private bool _hasResult;

    /// <summary>整理真的移动了文件时触发（视图据此提示并把会话作废）。</summary>
    public event EventHandler<int>? FilesMoved;

    /// <summary>
    /// 生成/刷新计划与建议。
    ///
    /// 只用内置规则，因此是同步计算 —— 返回 <see cref="Task"/> 只是为了
    /// 保持调用方（视图）的写法不变。
    /// </summary>
    public Task RefreshAsync()
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        IsBusy = true;
        HasResult = false;
        ResultText = string.Empty;

        try
        {
            var plan = _planner.Plan(_entries, _rootIsFresh, _rootDirectory);
            _plan = plan;

            BuildRows(plan);
            ApplyBanner(plan);
            BuildTips();
        }
        finally
        {
            IsBusy = false;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 执行整理。调用方（视图）必须先拿到用户的明确确认。
    /// </summary>
    /// <returns>移动成功的文件数。</returns>
    public async Task<int> ApplyAsync()
    {
        if (IsBusy || HasUndo || _plan is null || _rootDirectory is null || !_plan.IsMovable)
        {
            return 0;
        }

        IsBusy = true;

        try
        {
            var plan = _plan;
            var root = _rootDirectory;
            var entryNames = _entries.Select(static e => e.FileName).ToArray();

            var result = await Task.Run(() => _executor.Execute(plan, root, entryNames));
            _undoJournal = result.UndoJournal;
            NotifyUndoState();

            ResultText = DescribeExecution(result);
            HasResult = true;

            if (result.MovedFiles.Count > 0)
            {
                // 目录结构已变，这份计划不能再用：再点一次必须重新生成
                _plan = null;
                IsMovable = false;
                FilesMoved?.Invoke(this, result.MovedFiles.Count);
            }

            return result.MovedFiles.Count;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<int> UndoAsync()
    {
        if (!CanUndo || _undoJournal is null) return 0;
        IsBusy = true;
        try
        {
            var result = await Task.Run(_undoJournal.Undo);
            ResultText = result.Blockers.Count > 0
                ? Localization.Get("无法撤销：文件已改变、原位置已被占用或路径无法确认。本次没有移动文件。")
                  + "\n" + string.Join("、", result.Blockers.Select(item => item.Detail).Take(8))
                : Localization.T($"已还原 {result.MovedFiles.Count} 个文件，剩余 {_undoJournal.RemainingCount} 个待还原。")
                  + (result.Failures.Count > 0 ? "\n" + Localization.Get("部分还原失败，请关闭占用文件的程序后重试。") : string.Empty);
            HasResult = true;
            NotifyUndoState();
            if (!HasUndo)
            {
                _plan = _planner.Plan(_entries, _rootIsFresh, _rootDirectory);
                BuildRows(_plan);
                ApplyBanner(_plan);
            }
            return result.MovedFiles.Count;
        }
        finally { IsBusy = false; }
    }

    private void NotifyUndoState()
    {
        OnPropertyChanged(nameof(HasUndo));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanApply));
    }

    /// <summary>把计划铺成表格。</summary>
    private void BuildRows(SmartOrganizePlan plan)
    {
        Rows.Clear();

        foreach (var suggestion in plan.Suggestions)
        {
            Rows.Add(new SmartOrganizeRow(
                suggestion.EntryName,
                FormatSize(suggestion.Size),
                _folderName(suggestion.Category),
                FormatBasis(suggestion.Basis, suggestion.BasisDetail),
                suggestion.TargetRelativePath.Length == 0
                    ? Localization.Get("保持原处（类型不确定）")
                    : suggestion.TargetRelativePath));
        }

        SummaryText = Localization.T($"共 {plan.Suggestions.Count} 项 · 按内置规则分类");
        OnPropertyChanged(nameof(HasRows));
    }

    /// <summary>算出建议并本地化。没有任何建议时给一句中性说明，面板不会空着。</summary>
    private void BuildTips()
    {
        Tips.Clear();

        var context = new FileAssistantContext(
            CompressedBytes: TryGetFileLength(_archivePath),
            AvailableFreeBytes: TryGetAvailableFreeSpace(_destinationDirectory),
            DestinationReady: _rootIsFresh,
            AlreadyExtracted: !string.IsNullOrWhiteSpace(_rootDirectory));

        foreach (var tip in FileAssistantRecommendations.Build(_entries, context))
        {
            Tips.Add(DescribeTip(tip));
        }

        if (Tips.Count == 0)
        {
            Tips.Add(new FileAssistantTipRow(
                Localization.Get("没有额外建议：上面的分类都按内置规则给出，可直接在下方核对。"),
                IsCaution: false));
        }
    }

    private static FileAssistantTipRow DescribeTip(FileAssistantTip tip) => tip.Kind switch
    {
        FileAssistantTipKind.ExtractFirst => new(
            Localization.Get("还没有本次解压新建的目录：请先解压到一个新目录再整理；预览不受影响。"),
            IsCaution: true),

        FileAssistantTipKind.PreserveStructure => new(
            Localization.T($"包内有子目录或工程文件（如 {JoinExamples(tip.Examples)}）：建议保留原有目录结构，不要打散重排。"),
            IsCaution: true),

        FileAssistantTipKind.ConvertImages => new(
            Localization.T($"含 {tip.Count} 张可转换的图片（如 {JoinExamples(tip.Examples)}）：可在「图片转换」里互转 PNG / JPG / BMP / GIF / TIFF，或合成 PDF。"),
            IsCaution: false),

        FileAssistantTipKind.ConvertDocumentsToPdf => new(
            Localization.T($"含 {tip.Count} 个可转 PDF 的文档（如 {JoinExamples(tip.Examples)}）：可在「文档转换」里转换，前提是本机已安装 Microsoft Office 或 LibreOffice。"),
            IsCaution: false),

        FileAssistantTipKind.LargeArchive => new(
            Localization.T($"压缩包本身就有 {FormatSize(tip.Bytes)}，解压后可能占用更多空间，请预留足够空间。"),
            IsCaution: false),

        FileAssistantTipKind.DiskSpaceShort => new(
            Localization.T($"解压后预计需要约 {FormatSize(tip.Bytes)}，目标磁盘可用 {FormatSize(tip.AvailableBytes ?? 0)}：空间可能不够，请先清理或换一个目录。"),
            IsCaution: true),

        FileAssistantTipKind.DiskSpaceEnough => new(
            Localization.T($"解压后预计需要约 {FormatSize(tip.Bytes)}，目标磁盘可用 {FormatSize(tip.AvailableBytes ?? 0)}，空间充足。"),
            IsCaution: false),

        _ => new(string.Empty, IsCaution: false),
    };

    private static string JoinExamples(IReadOnlyList<string> examples)
        => examples.Count == 0 ? string.Empty : string.Join("、", examples);

    private void ApplyBanner(SmartOrganizePlan plan)
    {
        IsMovable = plan.IsMovable;
        BannerText = plan.IsMovable
            ? Localization.Get("可以整理：确认后会把文件移动到下面的分类文件夹")
            : Localization.Get("只预览：不会移动任何文件");

        ReasonText = plan.IsMovable ? string.Empty : DescribeReason(plan);
    }

    private static string DescribeReason(SmartOrganizePlan plan)
    {
        var reason = plan.Reason switch
        {
            OrganizeSafetyReason.HasSubdirectories =>
                Localization.Get("这个压缩包里有子目录，保持原样只做预览。"),
            OrganizeSafetyReason.LooksLikeProject =>
                Localization.Get("这个压缩包看起来是一个项目（含工程/依赖标志文件），只做预览。"),
            OrganizeSafetyReason.UncertainEntries =>
                Localization.T($"有 {plan.UncertainCount} 个文件无法判断类型，只做预览。"),
            OrganizeSafetyReason.NameCollision =>
                Localization.Get("整理后会出现同名文件，只做预览（本程序不会覆盖已有文件）。"),
            OrganizeSafetyReason.RootNotReady =>
                Localization.Get("还没有由本次解压新建出来的目录：只能预览，不能移动。"),
            OrganizeSafetyReason.NothingToOrganize =>
                Localization.Get("没有可整理的条目"),
            _ => string.Empty,
        };

        return plan.Details.Count == 0
            ? reason
            : reason + "\n" + Localization.T($"例如：{string.Join("、", plan.Details)}");
    }

    private static string DescribeExecution(OrganizeExecutionResult result)
    {
        if (!result.Executed)
        {
            var blockers = result.Blockers
                .Select(static b => Localization.Get(BlockerText(b.Kind)) + "：" + b.Detail)
                .Distinct()
                .Take(5);

            return Localization.Get("没有移动任何文件。") + "\n" + string.Join("\n", blockers);
        }

        var text = Localization.T($"已移动 {result.MovedFiles.Count} 个文件。");

        if (result.Failures.Count > 0)
        {
            var failures = result.Failures
                .Take(5)
                .Select(static f => f.EntryName + "：" + f.Reason);

            text += "\n" + Localization.T($"有 {result.Failures.Count} 个文件移动失败：") + "\n" + string.Join("\n", failures);
        }

        return text;
    }

    private static string BlockerText(OrganizeBlockerKind kind) => Localization.Get(kind switch
    {
        OrganizeBlockerKind.PlanNotMovable => "这份计划不允许移动",
        OrganizeBlockerKind.RootUnusable => "解压目录不可用",
        OrganizeBlockerKind.SourceNotFromArchive => "无法确认该文件来自本次解压",
        OrganizeBlockerKind.TargetUnsafe => "目标位置不安全",
        _ => "目标位置已有同名文件（不会覆盖）",
    });

    private static string FormatBasis(OrganizeBasis basis, string detail)
    {
        if (basis == OrganizeBasis.Unknown || string.IsNullOrWhiteSpace(detail))
        {
            return Localization.Get("无法判断");
        }

        var name = Localization.Get(basis switch
        {
            OrganizeBasis.Extension => "扩展名",
            OrganizeBasis.FileName => "文件名",
            _ => "原路径",
        });

        return name + " " + detail;
    }

    /// <summary>读压缩包文件大小；读不到按 0（当作未知，不给体积提示）。</summary>
    private static long TryGetFileLength(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return 0;
        }

        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return 0;
        }
    }

    /// <summary>读目标磁盘可用空间；拿不到返回 <see langword="null"/>（宁可不显示，也不猜）。</summary>
    private static long? TryGetAvailableFreeSpace(string? rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            return null;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(rootDirectory));

            return string.IsNullOrEmpty(root)
                ? null
                : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F1} KB",
        _ => $"{bytes} B"
    };
}
