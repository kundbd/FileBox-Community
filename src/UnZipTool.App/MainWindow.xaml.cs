using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;
using UnZipTool.App.Help;
using UnZipTool.App.Services;

namespace UnZipTool.App;

/// <summary>
/// 主窗口后台代码：只承担纯视图行为——
/// 文件/目录对话框、拖放高亮、解压结果弹窗。
/// 业务命令（打开 / 解压到此处 / 解压到桌面 / 取消）全部通过 XAML 绑定到
/// MainViewModel 的 RelayCommand，本文件不包含任何业务逻辑。
/// </summary>
public partial class MainWindow : Window, IArchivePasswordProvider, IOutputConflictProvider, ICompressionPasswordProvider, IMissingOutputDirectoryProvider
{
    private readonly MainViewModel _viewModel;

    /// <summary>处理记录窗口单例：重复点按钮只激活已打开的那个，不再开第二个。</summary>
    private ProcessingRecordsWindow? _processingRecordsWindow;

    private void CompressionPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy) return;
        if (_viewModel.SelectedFormat != ArchiveWriteFormat.Zip && _viewModel.CompressionPassword is null)
        {
            MessageBox.Show(this, Localization.Get("请先选择 ZIP 格式，再设置密码。"), Localization.Get("设置密码")); return;
        }
        var dialog = new CompressionPasswordWindow(_viewModel.CompressionPassword) { Owner = this };
        if (dialog.ShowDialog() == true) _viewModel.SetCompressionPassword(dialog.Password);
    }
    private Brush? _defaultDragBackground;
    private Brush? _defaultDashStroke;

    public MainWindow()
    {
        InitializeComponent();
        Localization.LanguageChanged += OnWorkspaceLanguageChanged;
        Closed += (_, _) => Localization.LanguageChanged -= OnWorkspaceLanguageChanged;

        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        AttachBackdropHooks();

        // 监听解压完成事件：成功 / 失败 / 取消 三种弹窗提示
        _viewModel.ExtractionCompleted += OnExtractionCompleted;

        // 文件检查的结果**不再弹 MessageBox**：ViewModel 把状态与文本暴露成可绑定属性，
        // 由「文件检查」卡片就地显示（见 MainWindow.xaml 的 EditorialCheckResultPanel）。

        // 加密压缩包：ViewModel 通过这个入口向用户索取密码（视图职责留在视图层）
        _viewModel.PasswordProvider = this;

        // 输出同名冲突：ViewModel 通过这个入口弹"替换 / 跳过 / 取消"确认（默认取消）
        _viewModel.OutputConflictProvider = this;

        // 用户显式输入 / 选择的输出目录不存在：ViewModel 通过这个入口提醒"未找到对应文件夹"
        _viewModel.MissingOutputDirectoryProvider = this;

        // 加密压缩重试：密码不保存，必须重新弹框确认（「仅重试失败」用）
        _viewModel.CompressionPasswordProvider = this;

        // 内容区行高随"是否已有内容"切换。
        //
        // Border 上不会让星号行长高（行仍按权重分配，多出的内容被 ClipToBounds 裁掉，
        // 表现为"UIA 能看到 4 行、界面上只显示 2 行"）。
        // 只有 Grid 自己的 RowDefinition.MinHeight 参与星号分配计算。
        // 先立即算一次（非解压模式要把行归零），再排一次"等布局稳定后"的重算 ——
        // 见 ScheduleContentRowHeightAdjust 里记录的"来回切模式后空提示压住列头"问题。
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (VisualTheme == AppVisualTheme.Minimal && IsLoaded &&
                e.PropertyName is nameof(MainViewModel.IsCreateMode) or nameof(MainViewModel.IsConvertMode) or nameof(MainViewModel.IsImageMode))
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (VisualTheme == AppVisualTheme.Minimal) RefreshVisualLayout();
                }), System.Windows.Threading.DispatcherPriority.Loaded);

            // 模式切换也要重算：非解压模式下这一行必须归零，否则会留下一大片空白
            if (e.PropertyName is nameof(MainViewModel.HasWorkToDo) or nameof(MainViewModel.IsExtractMode) or nameof(MainViewModel.IsBusy))
            {
                // 只在解压模式且非忙碌时接管内容区，进出这两个状态都要重建 / 还原布局。
                // 用 SceneActive（而不是逐个列举主题）保证新增主题不会漏掉这条重建入口。
                if ((VisualTheme is AppVisualTheme.Space or AppVisualTheme.Minimal || IsOrbitalSceneTheme || IsStudioTheme)
                    && IsLoaded &&
                    e.PropertyName is nameof(MainViewModel.IsExtractMode) or nameof(MainViewModel.IsBusy))
                    RefreshVisualLayout();

                // 忙碌也影响星河背景是否继续动（忙碌时必须停）
                RefreshGalaxyBackdrop();
                ApplyContentRowHeight();
                ScheduleContentRowHeightAdjust();
            }
        };
        ApplyContentRowHeight();

        // 首次布局完成后补算一次：构造期的 RowsThatFit 只能给保守值
        Loaded += OnLoadedAdjustContentRowHeight;
        Loaded += (_, _) =>
        {
            SetValue(VisualThemeProperty, AppTheme.CurrentVisualTheme);
            RefreshVisualLayout();
        };

        // 窗口尺寸变化时重算能放几行（ApplyContentRowHeight 内有重入保护，
        // "改高度 → 又触发 SizeChanged"不会形成循环）
        SizeChanged += (_, args) =>
        {
            ApplyContentRowHeight();
            if ((args.PreviousSize.Height >= 720) != (args.NewSize.Height >= 720))
                SyncFeatureNavigation();
        };

        // 单包内容面板的真实高度变了（例如回解压模式那一刻），也补排一次重算：
        // 窗口尺寸没变时只有这里和 PropertyChanged 能察觉到布局已经不同了。
        SingleArchivePanel.SizeChanged += OnContentPanelSizeChanged;

        // 队列"清空过再填满"时，DataGrid 可能停在"没有选中项"的状态：
        // XAML 里的 SelectedIndex="0" 只是首次生效的本地值，清空时框架会把有效值改成 -1，
        // 之后重新有内容不一定会自己恢复。没有选中项时「移出列表」与文件助手都不可用，
        // 看起来像功能坏了 —— 所以这里补一次选中。
        //
        // 延后一拍（Dispatcher.Background）执行：等框架自己那轮选中更新跑完再补，
        // 避免两者互相覆盖（集合变化与选中更新都在同一个同步块里完成）。
        _viewModel.BatchItems.CollectionChanged += (_, _) =>
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(RestoreBatchSelectionIfMissing));

        // 记住拖拽区默认外观，供拖放高亮结束后还原
        _defaultDragBackground = DragArea.Background;
        _defaultDashStroke = DragDash.Stroke;
        // 生产路径：右键菜单「用 UnZipTool 打开」传进来的 --open <压缩包>。
        // 必须放在窗口 Loaded 之后：那时 ViewModel 与绑定都已就绪。
        Loaded += OnLoadedStartupArchive;

        // 生产路径：右键菜单「用 文件盒子 压缩」传进来的 --compress <文件或文件夹>。
        Loaded += OnLoadedStartupCompress;
    }

    /// <summary>
    /// 窗口加载完成后载入 <c>--open</c> 指定的压缩包（右键菜单「用 UnZipTool 打开」）。
    ///
    /// 只处理这一个参数；没传时立即返回，不影响正常启动。
    /// </summary>
    private async void OnLoadedStartupArchive(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedStartupArchive;

        if (App.StartupArchivePath is not { Length: > 0 } path)
        {
            return;
        }

        // 与用户点「浏览」走同一条路径：格式检测 → 读条目 → 显示到表格
        await _viewModel.LoadFilesAsync([path]);
    }

    /// <summary>
    /// 窗口加载完成后处理 <c>--compress</c> 指定的来源（右键菜单「用 文件盒子 压缩」）。
    ///
    /// 只切到压缩模式并把这一个文件 / 文件夹预填进来源列表，
    /// **不自动压缩** —— 用户仍要自己选格式与输出位置，再点「开始」。
    /// 没传该参数时立即返回，正常启动不受影响。
    /// </summary>
    private void OnLoadedStartupCompress(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedStartupCompress;

        if (App.StartupCompressPath is not { Length: > 0 } path)
        {
            return;
        }

        CreateModeTab.IsChecked = true;
        _viewModel.IsCreateMode = true;
        _viewModel.AddSourcePaths([path]);
    }

    // ─────────────────────────────────────────────────────────────
    // 包内搜索与选择性解压
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 列表选中项变化 → 把数量写回 ViewModel（驱动「仅解压选中」按钮的显隐与文案）。
    ///
    /// 选中状态属于 DataGrid，ViewModel 拿不到，所以这里是单向同步：
    /// View 知道选中了什么，VM 只知道"选了几个"。
    /// </summary>
    private void EntriesGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => _viewModel.SelectionCount = EntriesGrid.SelectedItems.Count;

    /// <summary>
    /// 「仅解压选中」：把选中条目的名字交给 ViewModel 去解。
    ///
    /// 这里只负责取出选中项 —— 路径检查、密码重试、进度上报都在 ViewModel 里，
    /// 与整包解压走同一套逻辑。
    /// </summary>
    private async void ExtractSelected_Click(object sender, RoutedEventArgs e)
    {
        var keys = EntriesGrid.SelectedItems
            .OfType<UnZipTool.Core.Models.ArchiveEntryInfo>()
            .Select(static entry => entry.FileName)
            .ToArray();

        await _viewModel.ExtractSelectedAsync(keys);
    }

    // ─────────────────────────────────────────────────────────────
    // 加密压缩包：向用户索取密码
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 实现 <see cref="IArchivePasswordProvider"/>：弹出密码输入框。
    ///
    /// ViewModel 只负责"发现需要密码"并调用这里，弹窗这件事留在视图层 ——
    /// 这样 ViewModel 的密码重试逻辑才能被单元测试覆盖。
    /// </summary>
    public string? RequestPassword(string archivePath, bool isRetry)
    {
        var dialog = new PasswordPromptWindow(archivePath, isRetry) { Owner = this };

        return dialog.ShowDialog() == true ? dialog.Password : null;
    }

    /// <summary>
    /// 实现 <see cref="ICompressionPasswordProvider"/>：重试加密压缩时重新弹出密码框。
    ///
    /// 关闭窗口 / 取消 = 不确认：返回 <c>Confirmed=false</c>，
    /// ViewModel 会中止这次重试，而不是拿空密码继续（那会产出未加密的压缩包）。
    /// </summary>
    public CompressionPasswordResponse RequestCompressionPassword(CompressionPasswordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 批量循环的续体可能落在后台线程上下文，统一切回 UI 线程再弹窗。
        if (!Dispatcher.CheckAccess())
        {
            return Dispatcher.Invoke(() => RequestCompressionPassword(request));
        }

        var dialog = new CompressionPasswordWindow(current: null) { Owner = this };

        return dialog.ShowDialog() == true
            ? new CompressionPasswordResponse(true, dialog.Password)
            : new CompressionPasswordResponse(false, null);
    }

    /// <summary>
    /// 实现 <see cref="IOutputConflictProvider"/>：目标已有同名内容时弹确认框。
    ///
    /// 三态按钮的语义：是 = 替换 / 继续，否 = 跳过这一项，取消 = 停止后续操作。
    /// **默认结果是「取消」** —— 直接按 Enter 或关掉窗口都不会覆盖任何文件。
    /// 这是"防止静默覆盖"的最后一道闸门：把结果默认值设成 No/Yes 都可能误覆盖。
    /// </summary>
    public OutputConflictDecision RequestDecision(OutputConflictRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 批量循环的续体可能落在后台线程上下文，统一切回 UI 线程再弹窗。
        if (!Dispatcher.CheckAccess())
        {
            return Dispatcher.Invoke(() => RequestDecision(request));
        }

        // 文案按冲突类型分开：文件同名说"覆盖"，目录已有内容只能整体说"继续会替换同名文件"。
        var headline = request.Kind == OutputConflictKind.ExistingDirectoryContent
            ? Localization.Get("输出目录已有内容，继续会替换其中的同名文件：")
            : Localization.Get("输出位置已有同名文件，继续会覆盖它：");

        var legend = string.Join(
            "\n",
            Localization.Get("是：替换同名文件并继续"),
            Localization.Get("否：跳过这一项（不写入）"),
            Localization.Get("取消：停止后续操作（默认）"));

        var affected = request.TargetPath;
        if (request.AffectedVolumes.Count > 0)
        {
            var parts = request.AffectedVolumes;
            headline = Localization.T($"将替换整组 {parts.Count} 个旧分卷。多出的旧卷会被移除。");
            affected = parts.Count == 1 ? parts[0] : $"{parts[0]}\n…\n{parts[^1]}";
        }
        var message = $"{headline}\n{affected}\n\n{legend}";

        var result = MessageBox.Show(
            this,
            message,
            Localization.Get("需要确认"),
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);

        return result switch
        {
            MessageBoxResult.Yes => OutputConflictDecision.Replace,
            MessageBoxResult.No => OutputConflictDecision.Skip,
            _ => OutputConflictDecision.Cancel,
        };
    }

    /// <summary>
    /// 实现 <see cref="IMissingOutputDirectoryProvider"/>：用户**显式输入 / 选择**的输出目录不存在时，
    /// 先在操作前提醒"未找到对应文件夹"，由用户决定是否新建该目录并继续。
    ///
    /// 直接关掉窗口（或按 X）时按「否」处理 —— 不新建目录、不写入任何文件。
    /// 应用自动填的默认输出目录不会走到这里（见 <c>MainViewModel.ConfirmOutputDirectoryAsync</c>）。
    /// </summary>
    public bool ConfirmCreateDirectory(string directory, string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        // 批量循环的续体可能落在后台线程上下文，统一切回 UI 线程再弹窗。
        if (!Dispatcher.CheckAccess())
        {
            return Dispatcher.Invoke(() => ConfirmCreateDirectory(directory, operation));
        }

        var message =
            Localization.Get("未找到对应文件夹：") + "\n" + directory + "\n\n"
            + Localization.Format("是否新建该文件夹并继续{0}？", operation) + "\n"
            + Localization.Get("否：取消本次操作（默认，不新建目录，也不写入任何文件）");

        var result = MessageBox.Show(
            this,
            message,
            Localization.Get("未找到对应文件夹"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        return result == MessageBoxResult.Yes;
    }

    // ─────────────────────────────────────────────────────────────
    // 内容区行高：在"可用空间"内尽量多显示条目
    // ─────────────────────────────────────────────────────────────

    // ─────────────────────────────────────────────────────────────
    // 内容卡片的固定开销，全部从设计令牌与 XAML 的实际取值推导
    //
    // **不要写死成一个数字。** 这里踩过一次，而且是很难发现的那种：
    //
    //   加搜索框之前：标题条 = 14 + 18(文字) + 10 = 42 → chrome = 42 + 38 = 80
    //   加了搜索框后：标题条 = 14 + 32(ControlHeight) + 10 = 56 → chrome = 56 + 38 = 94
    //
    // 常量还停在 80，于是内容区每屏少算 14 逻辑像素（≈ 0.41 行），
    // **最后一个可见行被裁掉约一半** —— 看起来像渲染故障，而不是"列表能滚动"。
    // 它只在"窗口恰好装得下 N 行"时显形，调窗口大小又时有时无，极难归因。
    //
    // 所以这里不再用魔法数字：令牌读资源，XAML 里的边距写成具名常量。
    // 以后谁改了标题条或列头，这里自动跟着变。
    // ─────────────────────────────────────────────────────────────

    /// <summary>标题条的上外边距（XAML：DockPanel Margin="18,14,18,10"）。</summary>
    private const double TitleBarMarginTop = 14;

    /// <summary>标题条的下外边距（同上）。</summary>
    private const double TitleBarMarginBottom = 10;

    /// <summary>列头高度（XAML：GridHeaderStyle 的 MinHeight）。</summary>
    private const double ColumnHeaderHeight = 38;

    /// <summary>
    /// 卡片自身的边框：<c>CardStyle</c> 的 BorderThickness=1，上下各 1。
    ///
    /// 这 2 像素**必须算进开销**：行是排进卡片的**内容区**的，
    /// 而内容区比卡片本身矮 2 像素。漏掉它的话，最后一行差 2 像素装不下 ——
    /// 表现是"底边被切掉一条"，比整行被裁更难发现。
    /// </summary>
    private const double CardBorderHeight = 2;

    /// <summary>
    /// 标题条里最高的元素是搜索框，所以标题条高度 = <c>ControlHeight</c>。
    /// 读设计令牌而不是写 32 —— 令牌改了这里跟着改。
    /// </summary>
    private double ControlHeight => (double)FindResource("ControlHeight");

    /// <summary>单行高度。同样读令牌，与数据表的 RowHeight 保证同源。</summary>
    private double ContentRowItemHeight => (double)FindResource("TableRowHeight");

    private const double BatchHintRowHeight = 19;

    private double ContentRowChromeHeight
    {
        get
        {
            static double Height(FrameworkElement element) => element.ActualHeight + element.Margin.Top + element.Margin.Bottom;
            return CardBorderHeight + ColumnHeaderHeight + (_viewModel.IsBatchMode
                ? Height(BatchTitleToolbar) + Height(BatchRuleHint) + (BatchEntriesGrid.ActualWidth < 880 ? 18 : 0)
                : Height(ArchiveTitleToolbar) + Height(ArchiveBrowserToolbar));
        }
    }

    /// <summary>
    /// 内容区为空（引导态）时，「空状态提示」自身需要的最小净高度
    /// （与 XAML 里 <c>ArchiveEmptyHint</c> 的 MinHeight 同源，见 ApplyContentRowHeight）。
    /// </summary>
    private const double EmptyHintMinHeight = 60;

    /// <summary>最多显示的行数 —— 再多就该靠列表滚动而不是撑高窗口。</summary>
    private const int ContentRowMaxVisibleRows = 5;

    /// <summary>内容区在 Grid 中的行索引。</summary>
    private const int ContentRowIndex = 4;

    /// <summary>弹性留白行的索引（它和内容区都是星号行，分配时互为竞争）。</summary>
    private const int SpacerRowIndex = 9;

    private bool _adjustingContentRow;

    private void ApplyContentRowHeight()
    {
        if (MinimalLayoutActive)
        {
            SetRowHeight(_viewModel.IsExtractMode ? new GridLength(1, GridUnitType.Star) : new GridLength(0), 0);
            return;
        }
        if (_adjustingContentRow)
        {
            return;
        }

        _adjustingContentRow = true;
        try
        {
            // ─────────────────────────────────────────────────────────────
            // 非解压模式：这一行必须**彻底收掉**（Height = 0），不能只靠子元素 Collapsed。
            //
            // 本行是星号行：内容虽然折叠了，**行本身仍会分到一半剩余空间**
            // （它和下方的"弹性留白"行同为 `*`，按权重平分）。
            // 表现出来就是"文档转换 / 图片转换界面上方一大片空白，
            // 内容被顶下去、底部按钮挤出窗口"。
            //
            // 之前还额外给它加了 MinHeight=110，使这个空白在任何模式下都至少 110px ——
            // 这个 bug 就是这么来的。修法是模式切换时直接把行高归零。
            // ─────────────────────────────────────────────────────────────
            if (!_viewModel.IsExtractMode)
            {
                SetRowHeight(new GridLength(0), 0);
                return;
            }

            // 回到星号行 —— 上一次可能是别的模式把它设成了 0
            var height = new GridLength(1, GridUnitType.Star);

            // 空表（单包还没打开）：只保证"提示两行字不被列头压住"的最低高度，不去抢行数；
            // 提示面板本身有 MinHeight = EmptyHintMinHeight，再加上列头那 38 的占位偏移
            // （XAML：ArchiveEmptyHint 的 Margin="0,38,0,0"，为的是在扣掉列头的净区域里居中）。
            if (_viewModel.ShowEmptyState)
            {
                SetRowHeight(height, ContentRowChromeHeight + EmptyHintMinHeight);
                return;
            }

            // 有包 / 批量：按当前窗口能放下的行数自适应（批量模式条数多，行也更多）
            SetRowHeight(height, ContentRowChromeHeight + (ContentRowItemHeight * RowsThatFit()));
        }
        finally
        {
            _adjustingContentRow = false;
        }
    }

    /// <summary>
    /// 只在值真的变化时写入 Height / MinHeight。
    ///
    /// 重复写入同一个值同样会让行定义失效并触发一轮布局，而本方法会被
    /// "延迟重算 + SizeChanged"反复调用 —— 不判等就会白白多出几轮布局。
    /// </summary>
    private void SetRowHeight(GridLength height, double minHeight)
    {
        if (ContentRow.Height != height)
        {
            ContentRow.Height = height;
        }

        if (!ContentRow.MinHeight.Equals(minHeight))
        {
            ContentRow.MinHeight = minHeight;
        }
    }

    /// <summary>
    /// 是否已经排了一次"布局稳定后重算"，用于合并同一轮里的重复通知。
    /// 只做合并，不做循环：每次通知最多排一次，回调执行完就复位。
    /// </summary>
    private bool _contentRowAdjustScheduled;

    /// <summary>
    /// 把一次内容区行高重算排到布局稳定之后（<see cref="DispatcherPriority.Loaded"/>）。
    ///
    /// ## 为什么立即算一次还不够
    ///
    /// <c>RowsThatFit()</c> 读的是 <c>MainGrid</c> 各行的 <c>ActualHeight</c>。来回切换四个模式
    /// （解压 → 压缩 / 转换 / 图片 → 再回解压）时，<c>IsExtractMode</c> 一变就立即重算，
    /// 读到的仍是**上一个模式**的行高，而"切回解压"时窗口尺寸没变、不会触发 SizeChanged ——
    /// 于是这次算出的行数一直错着：内容区偏矮，空状态提示被列头压住。
    ///
    /// 排到 Loaded 优先级执行，是为了等在它后面排队的那些"模式可见性 / 行高"布局跑完；
    /// Loaded 在 Render 之前，用户看不到中间态。
    /// </summary>
    private void ScheduleContentRowHeightAdjust()
    {
        if (_contentRowAdjustScheduled)
        {
            return;
        }

        _contentRowAdjustScheduled = true;

        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() =>
            {
                _contentRowAdjustScheduled = false;
                ApplyContentRowHeight();
            }));
    }

    /// <summary>窗口首次布局完成后补算一次（构造期的 <c>RowsThatFit</c> 只能给保守值）。</summary>
    private void OnLoadedAdjustContentRowHeight(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedAdjustContentRowHeight;
        ScheduleContentRowHeightAdjust();
    }

    /// <summary>
    /// 单包内容面板（<c>SingleArchivePanel</c>）的真实尺寸变化后补算一次：
    /// 模式切换会改变它的显隐与高度，但窗口尺寸没变，SizeChanged 不会自己触发。
    /// </summary>
    private void OnContentPanelSizeChanged(object sender, SizeChangedEventArgs e)
        => ScheduleContentRowHeightAdjust();

    /// <summary>
    /// 当前窗口尺寸下内容区能容纳几行（1 ~ <see cref="ContentRowMaxVisibleRows"/>）。
    ///
    /// 可用空间 = 整个 Grid 高度 − 除「内容区」与「弹性留白」外所有行的实际高度。
    /// 弹性留白行排除了是因为它本来就是被压缩的那一行：空间紧张时它可以归零。
    /// </summary>
    private int RowsThatFit()
    {
        // 它的行高反馈全是 0 —— 这时候按**真实文件卡**的实际高度算能放几行。
        if (SceneActive)
        {
            var sceneAvailable = ArchiveContentCard.ActualHeight - ContentRowChromeHeight;
            if (double.IsNaN(sceneAvailable) || sceneAvailable <= 0)
            {
                return 2;
            }

            return Math.Clamp((int)Math.Floor(sceneAvailable / ContentRowItemHeight), 1, ContentRowMaxVisibleRows);
        }

        // A Grid can arrange larger than its viewport when row minimums overflow. Do not feed that expanded
        // height back into the next minimum calculation; reserve the real window space and its bottom margin.
        // ShellBottomReserveHeight：空间工作台的底部导航行也在主内容区之下，同样要预留
        // （其它主题为 0，行为不变），否则内容最小高度会把底部导航挤出窗口。
        var top = MainGrid.TransformToAncestor(this).Transform(new Point()).Y;
        var gridHeight = Math.Max(0, ActualHeight - top - MainGrid.Margin.Bottom - 2 - ShellBottomReserveHeight);

        if (double.IsNaN(gridHeight) || gridHeight <= 0)
        {
            // 首次布局尚未完成：给个保守值，布局完成后 SizeChanged 会再算一次
            return 2;
        }

        var fixedRowsHeight = 0.0;
        for (var i = 0; i < MainGrid.RowDefinitions.Count; i++)
        {
            if (i is ContentRowIndex or SpacerRowIndex)
            {
                continue;
            }

            fixedRowsHeight += MainGrid.RowDefinitions[i].ActualHeight;
        }

        var available = gridHeight - fixedRowsHeight - ContentRowChromeHeight;
        var rows = (int)Math.Floor(available / ContentRowItemHeight);

        return Math.Clamp(rows, 1, ContentRowMaxVisibleRows);
    }

    // ─────────────────────────────────────────────────────────────
    // ① 拖拽：格式检测 → OpenArchive → 显示文件列表
    //    （实际逻辑在 MainViewModel.LoadFileAsync 中，这里只转发路径）
    // ─────────────────────────────────────────────────────────────

    private static bool IsFileDrop(DragEventArgs e)
        => e.Data.GetDataPresent(DataFormats.FileDrop);

    /// <summary>允许的拖放效果：只接受"复制"。</summary>
    private const DragDropEffects AcceptedDropEffect = DragDropEffects.Copy;

    /// <summary>
    /// 窗口级拖入判定（PreviewDragOver）。
    ///
    /// 用 Preview 而不是冒泡的 DragOver：DataGrid / TextBox 内部有各自的
    /// 拖放处理，冒泡事件会在到达窗口之前被吃掉；Preview 自根向下先经过窗口，
    /// 四个模式都能统一判定并给出光标效果。
    ///
    /// 只接受 Copy：不做移动语义（拖放只是"加入列表"，源文件不动）。
    /// </summary>
    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        var accept = IsFileDrop(e) && !_viewModel.IsBusy;

        if (accept
            && (e.AllowedEffects & AcceptedDropEffect) == 0)
        {
            // 源只允许 Move（例如从某些虚拟位置拖出）时不假装能复制
            accept = false;
        }

        e.Effects = accept ? AcceptedDropEffect : DragDropEffects.None;

        // 仅解压模式有拖放虚线区需要高亮；其它模式只是接受拖入
        SetDragHighlight(accept && _viewModel.IsExtractMode);

        e.Handled = true;
    }

    /// <summary>拖拽离开投放区：恢复默认外观。</summary>
    private void DragArea_OnDragLeave(object sender, DragEventArgs e)
        => SetDragHighlight(false);

    /// <summary>拖拽区点击 = 打开文件浏览对话框（与“浏览”按钮同一行为）。</summary>
    private void DragArea_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        => BrowseArchiveButton_Click(sender, e);

    /// <summary>
    /// 窗口级拖入落地（PreviewDrop）：按当前模式分流，四个模式都支持直接拖入。
    ///
    /// 先置 <c>Handled = true</c> 再 <c>await</c>：标记要在第一个 await 之前完成，
    /// 否则事件继续下沉到子元素，同一批文件会被处理两次。
    /// </summary>
    private async void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        SetDragHighlight(false);

        if (_viewModel.IsBusy)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        if (!IsFileDrop(e)
            || (e.AllowedEffects & AcceptedDropEffect) == 0
            || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = AcceptedDropEffect;

        // 分流规则与各模式的「添加」按钮完全一致：
        // 过滤和转换计划都由 ViewModel 里那套现成逻辑决定，这里不重复实现。
        if (_viewModel.IsCreateMode)
        {
            // 压缩来源：文件和文件夹都收
            _viewModel.AddSourcePaths(files);
            return;
        }

        if (_viewModel.IsConvertMode)
        {
            _viewModel.AddConvertFiles(files);
            return;
        }

        if (_viewModel.IsImageMode)
        {
            _viewModel.AddImageFiles(files);
            return;
        }

        // 解压：拖入 = 追加。
        //
        // 「浏览 / 打开」仍然是替换语义；只有拖放走追加，且首次单独一个包仍保持
        // 单包预览，已加载单包再拖包则提升为批量并保留原包。
        await _viewModel.AppendDroppedArchivesAsync(files);
    }

    /// <summary>拖拽高亮：虚线与背景切换为主题强调色（浅透明度）。</summary>
    private void SetDragHighlight(bool highlight)
    {
        if (MinimalLayoutActive)
        {
            _minimalDragging = highlight;
            DragDash.StrokeDashArray = highlight ? null : new DoubleCollection { 4, 3 };
            DragDash.SetResourceReference(Controls.DashedRoundedRectangle.StrokeProperty, highlight ? "AccentSolidBrush" : "CardStrokeColorDefaultBrush");
            DragArea.SetResourceReference(Border.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
            _updateMinimalGlyph?.Invoke();
            return;
        }
        if (highlight && TryFindResource("AccentSolidBrush") is SolidColorBrush accent)
        {
            DragDash.Stroke = accent;
            DragArea.Background = new SolidColorBrush(accent.Color) { Opacity = 0.15 };
        }
        else
        {
            DragDash.SetResourceReference(Controls.DashedRoundedRectangle.StrokeProperty, "DragDashBrush");
            // 拖放高亮结束后要还原成**场景卡面**而不是旧底色
            if (SceneActive && _referenceDragCardBackground is { } sceneCard)
            {
                DragArea.Background = sceneCard;
            }
            else
            {
                DragArea.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "HeroBackgroundBrush");
            }
        }
    }

    // ─────────────────────────────────────────────────────────────
    // ② “浏览”按钮：OpenFileDialog 过滤压缩文件格式
    // ─────────────────────────────────────────────────────────────

    private async void BrowseArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Localization.Get("选择压缩包（可多选批量解压）"),
            Filter = Localization.Get("压缩包文件") + "|*.zip;*.rar;*.7z;*.tar;*.tgz;*.gz;*.bz2;*.xz|" + Localization.Get("所有文件") + "|*.*",
            // 多选：选 1 个是单包预览，选多个进入批量解压
            Multiselect = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            await _viewModel.LoadFilesAsync(dialog.FileNames);
        }
    }

    // ─────────────────────────────────────────────────────────────
    // ②b 双击条目：解到临时目录后交给系统默认程序打开
    // ─────────────────────────────────────────────────────────────

    /// <summary>只在内置预览器中显示内容，不启动包内程序。</summary>
    private async void EntriesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EntriesGrid.SelectedItem is not UnZipTool.Core.Models.ArchiveEntryInfo entry)
        {
            return;
        }

        var preview = await _viewModel.ReadSafePreviewAsync(entry.FileName);
        if (preview is null) return;
        try { new Views.ArchivePreviewWindow(entry.FileName, preview) { Owner = this }.Show(); }
        catch (Exception error) { _viewModel.StatusText = Localization.Get("预览失败：") + error.Message; }
    }

    // ─────────────────────────────────────────────────────────────
    // ③ “…”按钮：选择解压目标目录
    //    .NET 8 WPF 内置 OpenFolderDialog（等价于 WinForms 的 FolderBrowserDialog，
    //    但原生 Fluent 风格；无需引用 System.Windows.Forms）
    // ─────────────────────────────────────────────────────────────

    private void BrowseOutputButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Localization.Get("选择解压目录")
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _viewModel.OutputDirectory = dialog.FolderName;
        }
    }

    // ─────────────────────────────────────────────────────────────
    // ③-b 智能整理入口
    //
    // 传入的信息决定"能不能真的移动文件"：
    // · 有本次解压记录、且解压目录是本次新建 → 计划在扁平列表上允许移动；
    // · 否则（还没解压 / 复用了旧目录）预览窗口照常打开，但只能看不能动。
    //   "新建目录"这条限制是为了保证"只动本次解出来的文件"。
    // ─────────────────────────────────────────────────────────────

    private async void SmartOrganize_Click(object sender, RoutedEventArgs e)
        => await ShowFileAssistantAsync();

    private async Task ShowFileAssistantAsync()
    {
        if (_viewModel.IsBusy)
        {
            return;
        }

        if (_viewModel.IsBatchMode)
        {
            await ShowBatchFileAssistantAsync();
            return;
        }

        var archivePath = _viewModel.ArchiveFilePath;

        if (string.IsNullOrWhiteSpace(archivePath) || _viewModel.Entries.Count == 0)
        {
            return;
        }

        var session = _viewModel.LastExtraction;
        var hasSession = session is not null
            && string.Equals(session.ArchivePath, archivePath, StringComparison.OrdinalIgnoreCase);

        var viewModel = new SmartOrganizeViewModel(
            _viewModel.Entries.ToList(),
            archivePath,
            hasSession ? session!.DestinationRoot : null,
            hasSession && session!.DestinationWasCreated,
            destinationDirectory: _viewModel.OutputDirectory);

        // 真的移动过文件之后，这次解压会话就不能再用了（目录结构已变）
        viewModel.FilesMoved += (_, _) => _viewModel.InvalidateExtractionSession();

        new SmartOrganizeWindow(viewModel) { Owner = this }.ShowDialog();
    }

    internal async Task RunFloatingToolAsync(UnZipTool.App.Background.FloatingTool tool, string[]? paths)
    {
        // Reuse the existing mode and input APIs. These only build pending lists or previews.
        if (tool == UnZipTool.App.Background.FloatingTool.Help)
        {
            ShowHelpPage();
            return;
        }
        var otherDialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(window =>
            window != this && window.IsVisible && window is not UnZipTool.App.Background.FloatingWidgetWindow
            && window is not HelpCenterWindow && window is not AboutWindow);
        if (otherDialog is not null) { otherDialog.Activate(); return; }
        foreach (var navigation in Application.Current.Windows.OfType<Window>()
            .Where(window => window.Owner == this && window is HelpCenterWindow or AboutWindow).ToArray()) navigation.Close();
        if (!IsEnabled) { Activate(); return; }
        if (_viewModel.IsBusy)
        {
            _viewModel.StatusText = Localization.Get("正在处理文件，请等待完成后再切换工具。");
            return;
        }
        switch (tool)
        {
            case UnZipTool.App.Background.FloatingTool.Compress:
                CreateModeTab.IsChecked = true;
                if (paths is { Length: > 0 }) _viewModel.AddSourcePaths(paths);
                return;
            case UnZipTool.App.Background.FloatingTool.Document:
                ConvertModeTab.IsChecked = true;
                if (paths is { Length: > 0 }) _viewModel.AddConvertFiles(paths);
                return;
            case UnZipTool.App.Background.FloatingTool.Image:
                ImageModeTab.IsChecked = true;
                if (paths is { Length: > 0 }) _viewModel.AddImageFiles(paths);
                return;
        }
        ExtractModeTab.IsChecked = true;
        if (paths is { Length: > 0 }) await _viewModel.AppendDroppedArchivesAsync(paths);
        if (tool != UnZipTool.App.Background.FloatingTool.Assistant) return;
        if (!_viewModel.IsBatchMode && _viewModel.Entries.Count == 0)
        {
            _viewModel.StatusText = Localization.Get("先选择一个压缩包，再打开文件助手查看建议。");
            return;
        }
        if (_viewModel.IsBatchMode && paths is { Length: > 0 })
        {
            var target = _viewModel.BatchItems.FirstOrDefault(item =>
                paths.Any(path => string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase)));
            if (target is not null) BatchEntriesGrid.SelectedItem = target;
        }
        await ShowFileAssistantAsync();
    }

    /// <summary>
    /// 批量模式的文件助手：读指定项（默认表格选中项）→ 预览建议。
    ///
    /// 只有该项**成功解压且拿到有效会话**时才传入根目录与"本次新建"标记，
    /// 此时助手才允许移动；其它情况一律只预览。
    /// 读取失败必须让用户看到原因：这里只负责弹窗提示，
    /// 不把异常改写成"没有建议"，否则用户会以为包里一切正常。
    /// </summary>
    private async Task ShowBatchFileAssistantAsync(UnZipTool.App.Models.BatchArchiveItem? target = null)
    {
        var item = target ?? BatchEntriesGrid.SelectedItem as UnZipTool.App.Models.BatchArchiveItem;

        if (item is null)
        {
            MessageBox.Show(
                this,
                Localization.Get("请先在列表里选中一个压缩包，再打开文件助手。"),
                Localization.Get("文件助手"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        // 只有读成功的条目还能再读一次：失败项根本没读出来，
        // 已完成项的文件已经落到磁盘，再来一次纯属多余。
        if (item.State is not (UnZipTool.App.Models.BatchItemState.Ready
            or UnZipTool.App.Models.BatchItemState.Done))
        {
            MessageBox.Show(
                this,
                Localization.T($"「{item.FileName}」当前状态为「{item.StateText}」，无法生成整理建议。") + "\n\n"
                + Localization.Get("请先等它读取完成，或换一个待解压的压缩包。"),
                Localization.Get("文件助手"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        IReadOnlyList<UnZipTool.Core.Models.ArchiveEntryInfo> entries;

        try
        {
            entries = await _viewModel.ReadBatchAssistantEntriesAsync(item.FilePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                Localization.T($"读取「{item.FileName}」失败：{ex.Message}"),
                Localization.Get("文件助手"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (entries.Count == 0)
        {
            // 取消密码输入等"无条目"的分支：状态栏已写明原因，这里再确认一次
            MessageBox.Show(
                this,
                Localization.T($"没能读出「{item.FileName}」的内容，暂时无法生成整理建议。"),
                Localization.Get("文件助手"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        // 成功解压才可能有会话；旧目录（DestinationWasCreated=false）只预览，不给移动
        var session = item.OrganizeSession;
        var hasSession = session is not null
            && string.Equals(session.ArchivePath, item.FilePath, StringComparison.OrdinalIgnoreCase);

        var viewModel = new SmartOrganizeViewModel(
            entries,
            item.FilePath,
            rootDirectory: hasSession ? session!.DestinationRoot : null,
            rootIsFresh: hasSession && session!.DestinationWasCreated,
            destinationDirectory: hasSession ? session!.DestinationRoot : item.OutputDirectory);

        viewModel.FilesMoved += (_, _) => item.OrganizeSession = null;

        new SmartOrganizeWindow(viewModel) { Owner = this }.ShowDialog();
    }

    // ─────────────────────────────────────────────────────────────
    // 批量队列：移出列表（只改列表，不碰磁盘）
    //
    // 三个入口共用同一套处理，保证"忙时拒绝"与"移除后选中相邻项"的行为完全一致：
    //   · 标题行右侧的「移出列表」按钮；
    //   · 队列表格的右键菜单；
    //   · 表格获得焦点时按 Delete。
    //
    // 本区域**不含任何删除文件的调用** —— 移出只针对队列，原压缩包留在原位置。
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 「移出列表」按钮 / 右键菜单：移出表格里当前选中的那一项。
    ///
    /// 右键路径下 <see cref="BatchEntriesGrid_PreviewMouseRightButtonDown"/> 已先把
    /// 光标下的行选中，所以这里读选中项就等于用户操作的那一行。
    /// </summary>
    private void RemoveBatchArchive_Click(object sender, RoutedEventArgs e)
    {
        if (BatchEntriesGrid.SelectedItem is UnZipTool.App.Models.BatchArchiveItem item)
        {
            RemoveBatchArchiveFromView(item);
        }
    }

    /// <summary>
    /// 移出指定项，并把选中落到相邻的有效项上。
    ///
    /// **忙时拒绝与"非当前成员拒绝"都由 <c>MainViewModel.RemoveBatchArchive</c> 判定**
    /// （它同时写好状态栏提示）—— 判定标准只有一处实现，视图不重复写一遍条件。
    /// 视图只负责它才管得了的事：把选中移到相邻项。
    /// </summary>
    private bool RemoveBatchArchiveFromView(UnZipTool.App.Models.BatchArchiveItem item)
    {
        var index = _viewModel.BatchItems.IndexOf(item);
        if (index < 0)
        {
            // 已经不在队列里（例如菜单是对着上一轮选中项打开的）：什么也不做
            return false;
        }

        if (!_viewModel.RemoveBatchArchive(item))
        {
            return false;
        }

        // 队列空了就没有相邻项可选（界面已切回空状态）；
        // 否则选中顶上来补位的那一项，移出末项时退回新的末位 —— 列表删除的常规落点。
        var count = _viewModel.BatchItems.Count;
        if (count > 0)
        {
            BatchEntriesGrid.SelectedIndex = Math.Min(index, count - 1);
            BatchEntriesGrid.ScrollIntoView(BatchEntriesGrid.SelectedItem);
        }

        return true;
    }

    /// <summary>队列重新有内容、但表格没有选中项时，选中第一行。</summary>
    private void RestoreBatchSelectionIfMissing()
    {
        if (BatchEntriesGrid.SelectedIndex < 0 && _viewModel.BatchItems.Count > 0)
        {
            BatchEntriesGrid.SelectedIndex = 0;
        }
    }

    /// <summary>
    /// 队列选中项变化 → 把"选中的是哪一项"写回 ViewModel。
    ///
    /// 与 <see cref="EntriesGrid_SelectionChanged"/> 同一套做法：选中状态属于 DataGrid，
    /// ViewModel 拿不到，只能由视图单向镜像。标题栏与右键菜单的「上移 / 下移」用它判定可用性
    /// （判定本身仍在 ViewModel 的 CanMoveBatchItem* 里，视图不重复写条件）。
    /// </summary>
    private void BatchEntriesGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => _viewModel.SelectedBatchItem = BatchEntriesGrid.SelectedItem as UnZipTool.App.Models.BatchArchiveItem;

    /// <summary>
    /// 「上移」按钮 / 右键菜单：把当前项在队列里往前挪一位。
    ///
    /// 只调用 ViewModel 的公开入口 —— "忙时拒绝"“有正在解压的项就整体拒绝”“已在队首”三条判定
    /// 都在那里（同时写好状态栏原因），视图不重复写一遍条件。
    /// </summary>
    private void MoveBatchArchiveUp_Click(object sender, RoutedEventArgs e)
        => MoveBatchArchiveInView(-1);

    /// <summary>「下移」按钮 / 右键菜单：把当前项在队列里往后挪一位。</summary>
    private void MoveBatchArchiveDown_Click(object sender, RoutedEventArgs e)
        => MoveBatchArchiveInView(1);

    /// <summary>
    /// 调序的公共落点：<paramref name="offset"/> 为 -1 上移、1 下移。
    ///
    /// 操作对象是**当前选中项**：右键路径下 PreviewMouseRightButtonDown 已先把光标下的行选中，
    /// 按钮路径下就是表格里高亮的那一行，两者取法一致。
    /// 挪动后把选中跟着带走 —— 否则用户连点两次「上移」会变成在挪另一个包。
    /// </summary>
    private void MoveBatchArchiveInView(int offset)
    {
        if (BatchEntriesGrid.SelectedItem is not UnZipTool.App.Models.BatchArchiveItem item)
        {
            return;
        }

        var moved = offset < 0
            ? _viewModel.MoveBatchArchiveUp(item)
            : _viewModel.MoveBatchArchiveDown(item);

        if (!moved)
        {
            // 拒绝原因已写在状态栏（忙碌 / 有正在运行的项 / 已在队首队尾）
            return;
        }

        BatchEntriesGrid.SelectedItem = item;
    }

    // ─────────────────────────────────────────────────────────────
    // 批量队列：每行独立动作（操作列按钮 / 右键菜单共用）
    //
    //   · 失败 → 「重试这一项」：只重新读取并解压这一项，其余项不动；
    //   · 成功 → 「打开目录」打开真实解压目录，「整理文件」打开文件助手预览整理。
    //
    // 判定（忙时拒绝、非当前成员、状态不对、目录不存在）统一下沉到
    // MainViewModel 与这里的守卫，视图不重复写业务条件。
    // ─────────────────────────────────────────────────────────────

    /// <summary>操作列按钮 / 右键菜单：取当前要操作的那一项。</summary>
    private UnZipTool.App.Models.BatchArchiveItem? ResolveBatchActionItem(object sender)
        => (sender as FrameworkElement)?.DataContext as UnZipTool.App.Models.BatchArchiveItem
           ?? BatchEntriesGrid.SelectedItem as UnZipTool.App.Models.BatchArchiveItem;

    /// <summary>「重试这一项」：失败项重新读取 + 解压，其余项对象与状态不变。</summary>
    private async void RetryBatchArchive_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveBatchActionItem(sender) is { } item)
        {
            await _viewModel.RetryBatchArchiveAsync(item);
        }
    }

    /// <summary>
    /// 「打开目录」：只对**已完成**的项打开它真正解压到的目录。
    ///
    /// 三项检查都在这里做一次：成员状态必须是 Done、当前不忙、目录确实存在；
    /// 用 <c>UseShellExecute = true</c> 交给系统资源管理器，失败必须给出反馈。
    /// </summary>
    private void OpenBatchOutputDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveBatchActionItem(sender) is not { } item)
        {
            return;
        }

        if (_viewModel.IsBusy)
        {
            // 代码层保护：忙碌时即使按钮状态没来得及刷新也不动作
            return;
        }

        if (!_viewModel.BatchItems.Contains(item) || item.State != UnZipTool.App.Models.BatchItemState.Done)
        {
            return;
        }

        var directory = item.LastOutputDirectory;

        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            MessageBox.Show(
                this,
                Localization.Get("这一项的目标目录已不存在：") + "\n" + directory,
                Localization.Get("打开目录"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                Localization.T($"无法打开目录：{ex.Message}") + "\n\n" + directory,
                Localization.Get("打开目录"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// 「整理文件」：只对**已完成**的这一项打开文件助手，作用对象是该按钮的 DataContext。
    /// 还没成功的项行内不显示这个按钮，仍可用顶栏文件助手预览。
    /// </summary>
    private async void OrganizeBatchItem_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            return;
        }

        if (ResolveBatchActionItem(sender) is { State: UnZipTool.App.Models.BatchItemState.Done } item
            && _viewModel.BatchItems.Contains(item))
        {
            await ShowBatchFileAssistantAsync(item);
        }
    }

    /// <summary>
    /// 右击队列行：先把光标下的那一行选中，再让右键菜单弹出。
    ///
    /// DataGrid 右击**不会**自动改选中项；不处理的话菜单会作用在上一行的选中项上，
    /// 用户以为移出的是自己右键的那一行。这里**不设 e.Handled** —— 菜单照常弹出。
    /// </summary>
    private void BatchEntriesGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        if (FindVisualAncestor<DataGridRow>(source) is { } row)
        {
            BatchEntriesGrid.SelectedItem = row.Item;
        }
    }

    /// <summary>
    /// Delete 键移出选中项。
    ///
    /// 挂在队列表格自己的 PreviewKeyDown 上：只有键盘事件路由经过这张表格时才会触发，
    /// 搜索框、解压目录等其它控件完全不受影响（这就是"不抢其它控件"的保证）。
    /// 表格是只读的、内部没有可编辑控件，额外的 TextBoxBase 判断是给将来留的防御。
    /// </summary>
    private void BatchEntriesGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete)
        {
            return;
        }

        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase)
        {
            return;
        }

        if (BatchEntriesGrid.SelectedItem is UnZipTool.App.Models.BatchArchiveItem item
            && RemoveBatchArchiveFromView(item))
        {
            // 真的移出了才吃掉按键；没有可移出的项时把 Delete 让给系统默认处理
            e.Handled = true;
        }
    }

    /// <summary>
    /// 沿**可视树**向上找第一个指定类型的祖先。
    ///
    /// 只用 VisualTreeHelper：鼠标事件的 OriginalSource 一定是可视元素；
    /// 碰到非 Visual 就停下，避免对非可视对象调用 GetParent 抛异常。
    /// </summary>
    private static T? FindVisualAncestor<T>(DependencyObject? current) where T : class
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = current is Visual visual ? VisualTreeHelper.GetParent(visual) : null;
        }

        return null;
    }

    // ─────────────────────────────────────────────────────────────
    // ④ 解压完成弹窗：成功 / 失败 / 取消
    //    （进度条、取消按钮均由 XAML 绑定 VM 的 ProgressText / CancelCommand 驱动，
    //      Progress<double> 回调在 VM 内经 Dispatcher 封送回 UI 线程）
    // ─────────────────────────────────────────────────────────────

    private void OnExtractionCompleted(object? sender, ExtractionCompletedEventArgs e)
    {
        // 事件可能来自后台线程上下文，统一经 Dispatcher 调度到 UI 线程再弹窗
        Dispatcher.InvokeAsync(() =>
        {
            if (MinimalLayoutActive && e.Result == ExtractionResult.Success)
            {
                _minimalCompleted = true;
                _minimalCompletedArchive = _viewModel.ArchiveFilePath;
                _updateMinimalGlyph?.Invoke();
                return;
            }
            var verb = Localization.Get(_viewModel.IsCreateMode ? "压缩"
                : _viewModel.IsConvertMode || _viewModel.IsImageMode ? "转换"
                : "解压");

            var (title, icon) = e.Result switch
            {
                ExtractionResult.Success => (Localization.T($"{verb}完成"), MessageBoxImage.Information),
                ExtractionResult.Skipped => (Localization.Get("已跳过"), MessageBoxImage.Information),
                ExtractionResult.Cancelled => (Localization.Get("已取消"), MessageBoxImage.Warning),
                _ => (Localization.T($"{verb}失败"), MessageBoxImage.Error)
            };

            MessageBox.Show(this, e.Message, title, MessageBoxButton.OK, icon);
        });
    }
    /// <summary>「帮助」入口：离线帮助中心（内容内嵌，不需要联网）。</summary>
    private void Help_Click(object sender, RoutedEventArgs e) => ShowHelpCenter();

    /// <summary>打开帮助中心窗口（单例）。托盘菜单的「帮助」也走这个方法。</summary>
    internal void ShowHelpCenter() => ShowHelpPage();
    /// <summary>
    /// F1：打开帮助中心。
    ///
    /// 用隧道的 PreviewKeyDown 而不是 KeyDown：焦点可能落在 DataGrid / 文本框里，
    /// 冒泡事件有可能被控件先处理掉，而 F1 应该是"无论焦点在哪都能用"的入口。
    /// </summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ActiveApplicationPage is not null)
        {
            e.Handled = true;
            HideApplicationPage();
            return;
        }
        if (e.Key == Key.F1)
        {
            e.Handled = true;
            ShowHelpCenter();
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    /// <summary>
    /// 「处理记录」入口：清简使用主窗口独立页，其他主题保留单例记录窗口。
    ///
    /// 用非模态 <c>Show()</c> 而不是 <c>ShowDialog()</c>：
    /// 用户可以一边看记录一边继续操作主窗口；处理中重试按钮会由命令自己禁用。
    /// </summary>
    private void ProcessingRecords_Click(object sender, RoutedEventArgs e)
    {
        if (VisualTheme == AppVisualTheme.Minimal)
        {
            ShowProcessingRecordsPage();
            return;
        }

        if (_processingRecordsWindow is { IsLoaded: true })
        {
            _processingRecordsWindow.Activate();
            return;
        }

        _processingRecordsWindow = new ProcessingRecordsWindow(_viewModel) { Owner = this };
        _processingRecordsWindow.Closed += (_, _) => _processingRecordsWindow = null;
        _processingRecordsWindow.Show();
    }

    private void About_Click(object sender, RoutedEventArgs e)
        => ShowSettingsPage();

    // ─────────────────────────────────────────────────────────────
    // ⑥ 模式切换：解压 / 压缩
    // ─────────────────────────────────────────────────────────────

    private void ExtractMode_Checked(object sender, RoutedEventArgs e)
    {
        // 四个模式的处理器完全对称：各自把自己设为 true，互斥由 ViewModel 内部处理。
        //
        // 以前这里是 `IsCreateMode = false`（想靠副作用间接触发通知），
        // 那是个隐蔽的 bug：该值本来就已经是 false，赋值不引起变化、不触发通知，
        // 于是点回解压时界面不刷新。改成对称写法后不再依赖副作用。
        //
        // XAML 里 IsChecked="True" 会在 InitializeComponent 期间触发，
        // 此时 _viewModel 还没构造好 —— 必须判空，否则启动即崩
        HideApplicationPage();
        HideProcessingRecordsPage();
        HideAutoExtractPage();
        if (_viewModel is not null)
        {
            _viewModel.IsExtractMode = true;
        }
    }

    private void CreateMode_Checked(object sender, RoutedEventArgs e)
    {
        HideApplicationPage();
        HideProcessingRecordsPage();
        HideAutoExtractPage();
        if (_viewModel is not null)
        {
            _viewModel.IsCreateMode = true;
        }
    }

    private void ConvertMode_Checked(object sender, RoutedEventArgs e)
    {
        HideApplicationPage();
        HideProcessingRecordsPage();
        HideAutoExtractPage();
        if (_viewModel is not null)
        {
            _viewModel.IsConvertMode = true;
        }
    }

    // ─────────────────────────────────────────────────────────────
    // ⑦ 图片转换：加图片、移除、选输出目录
    // ─────────────────────────────────────────────────────────────

    private void ImageMode_Checked(object sender, RoutedEventArgs e)
    {
        HideApplicationPage();
        HideProcessingRecordsPage();
        HideAutoExtractPage();
        if (_viewModel is not null)
        {
            _viewModel.IsImageMode = true;
        }
    }

    private void AddImageFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Localization.Get("选择要转换的图片"),
            Multiselect = true,
            Filter = Localization.Get("图片") + "|*.png;*.jpg;*.jpeg;*.jpe;*.jfif;*.bmp;*.gif;*.tif;*.tiff;*.ico"
                     + "|" + Localization.Get("所有文件") + "|*.*",
        };

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.AddImageFiles(dialog.FileNames);
        }
    }

    private void RemoveImageFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path })
        {
            _viewModel.RemoveImageFile(path);
        }
    }

    private void BrowseImageOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Localization.Get("选择图片输出目录"),
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _viewModel.ImageOutputDirectory = dialog.FolderName;
        }
    }

    // ─────────────────────────────────────────────────────────────
    // ⑧ 文档转换：加文件、移除、选输出目录
    // ─────────────────────────────────────────────────────────────

    private void AddConvertFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Localization.Get("选择要转换的文档"),
            Multiselect = true,
            Filter = Localization.Get("可转换的文档") + "|*.doc;*.docx;*.rtf;*.odt;*.txt;*.md;"
                     + "*.xls;*.xlsx;*.ods;*.csv;*.ppt;*.pptx;*.odp;"
                     + "*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp"
                     + "|" + Localization.Get("所有文件") + "|*.*",
        };

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.AddConvertFiles(dialog.FileNames);
        }
    }

    private void RemoveConvertFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path })
        {
            _viewModel.RemoveConvertFile(path);
        }
    }

    /// <summary>
    /// 「指定引擎位置」：让用户直接指出 soffice.exe。
    ///
    /// 自动探测永远覆盖不全（便携版在 U 盘上、企业装在自定路径、
    /// 管理安装副本不写注册表）。没有这个入口，这些用户会看到
    /// 「未检测到 LibreOffice」却明明装着一个，而且毫无办法。
    /// 选完立刻持久化并刷新队列，不用重启程序。
    /// </summary>
    private void LocateEngine_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Localization.Get("找到 LibreOffice 的 soffice.exe"),
            Filter = Localization.Get("LibreOffice 主程序") + "|soffice.exe|" + Localization.Get("所有程序") + "|*.exe",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var chosen = dialog.FileName;

        // 选错的补救成本很低，但要给出可理解的判断依据：
        // soffice.exe 必然和 soffice.bin / mergedlo.dll 在一起
        var directory = Path.GetDirectoryName(chosen);
        if (directory is null || !File.Exists(Path.Combine(directory, "soffice.bin")))
        {
            var proceed = MessageBox.Show(
                this,
                Localization.Get("这个位置看起来不是 LibreOffice 的 program 目录（同目录下没有 soffice.bin）。仍然要用它吗？"),
                Localization.Get("位置可疑"), MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (proceed != MessageBoxResult.Yes)
            {
                return;
            }
        }

        ConverterSettings.Save(chosen);
        _viewModel.RefreshEnginesCommand.Execute(null);
    }

    private void BrowseConvertOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Localization.Get("选择转换后的输出目录"),
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _viewModel.ConvertOutputDirectory = dialog.FolderName;
        }
    }

    // ─────────────────────────────────────────────────────────────
    // ⑧ 压缩：来源与输出位置
    // ─────────────────────────────────────────────────────────────

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Localization.Get("选择要压缩的文件"),
            Multiselect = true,
            Filter = Localization.Get("所有文件") + "|*.*",
        };

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.AddSourcePaths(dialog.FileNames);
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Localization.Get("选择要压缩的文件夹"),
            Multiselect = true,
        };

        if (dialog.ShowDialog(this) == true && dialog.FolderNames.Length > 0)
        {
            _viewModel.AddSourcePaths(dialog.FolderNames);
        }
    }

    private void RemoveSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path })
        {
            _viewModel.RemoveSource(path);
        }
    }

    private void BrowseDestination_Click(object sender, RoutedEventArgs e)
    {
        var format = _viewModel.SelectedFormat;
        var extension = _viewModel.IsSelfExtracting ? ".exe" : ArchiveWriteFormats.Extension(format);

        var dialog = new SaveFileDialog
        {
            Title = Localization.Get("选择保存位置"),
            FileName = _viewModel.DestinationPath is { Length: > 0 } existing
                ? Path.GetFileName(existing)
                : "archive" + extension,

            // 只列当前格式的扩展名：避免用户选了 tar.gz 却存成 .zip 造成误解
            Filter = $"{(_viewModel.IsSelfExtracting ? Localization.Get("自解压 EXE（需 .NET 10 桌面运行时）") : ArchiveWriteFormats.DisplayName(format))}|*{extension}"
                     + "|" + Localization.Get("所有文件") + "|*.*",
            DefaultExt = extension,
        };

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.DestinationPath = dialog.FileName;
        }
    }
}
