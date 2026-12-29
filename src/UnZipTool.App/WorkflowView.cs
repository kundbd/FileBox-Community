using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Scheduling;

namespace UnZipTool.App;

/// <summary>工作流规则与执行记录。仅在页面可见时刷新任务列表。</summary>
public sealed class WorkflowView : UserControl
{
    /// <summary>操作按钮统一高度（真实可点面积）。</summary>
    private const double ActionHeight = 44;

    private const string StepsHintDefault =
        "先解压，再依次执行所选步骤。某一步失败时，后续步骤会跳过。";

    private readonly bool _isInline;
    private TextBox _selectedDetails = null!;
    private readonly AutomationCoordinator _coordinator;

    private readonly TextBox _sourceDirBox;
    private readonly TextBox _outputDirBox;
    private readonly TextBlock _conflictErrorText;
    private readonly TextBlock _stepsHintText;
    private readonly TextBlock _monitorMessage = new() { TextWrapping = TextWrapping.Wrap };
    private WorkflowOptions _loadedOptions = new();
    private string? _configurationError;
    private readonly CheckBox _extractCheck;
    private readonly CheckBox _convertImageCheck;
    private readonly ComboBox _imageFormatBox;
    private readonly CheckBox _convertDocCheck;
    private readonly CheckBox _organizeCheck;
    private readonly TextBox _settleBox;
    private readonly ComboBox _retryBox;

    private readonly Button _saveButton;
    private readonly Button _runManualButton;
    private readonly Button _monitorToggleButton;

    private readonly DataGrid _runsGrid;
    private readonly DispatcherTimer _refreshTimer;

    private string _runsSnapshot = string.Empty;

    public Action? RequestHide { get; set; }

    public WorkflowView(AutomationCoordinator coordinator, bool isInline = true)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _isInline = isInline;
        // The ModernWpf scrollbar transition can target a missing background
        // when the content starts or stops overflowing during a resize.
        Resources[typeof(ScrollBar)] = new Style(typeof(ScrollBar));

        if (isInline)
        {
            SetResourceReference(BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        }
        else
        {
            Margin = new Thickness(24, 20, 24, 16);
        }

        var rootScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        Content = rootScroll;

        var stack = new StackPanel
        {
            Margin = isInline ? new Thickness(28, 20, 28, 24) : new Thickness(0),
            MaxWidth = 1100,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        rootScroll.Content = stack;

        // 1. 顶部标题栏
        var titlePanel = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        var heading = new TextBlock
        {
            FontSize = isInline ? 32 : 22,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = isInline ? FontWeights.Light : FontWeights.SemiBold,
        };
        heading.SetResourceReference(TextBlock.TextProperty, "自动化工作流");
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        titlePanel.Children.Add(heading);

        var subtitle = new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        subtitle.SetResourceReference(TextBlock.TextProperty, "自动处理新压缩包，每个包使用独立文件夹，源文件会保留。");
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        titlePanel.Children.Add(subtitle);
        stack.Children.Add(titlePanel);

        // 3. 规则配置卡片
        var configCard = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 16, 20, 18),
            Margin = new Thickness(0, 0, 0, 20),
        };
        configCard.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        configCard.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        configCard.SetResourceReference(Border.CornerRadiusProperty, "WorkspaceCardRadius");

        var configStack = new StackPanel();
        configCard.Child = configStack;

        var configTitle = new TextBlock
        {
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 14),
        };
        configTitle.SetResourceReference(TextBlock.TextProperty, "工作流规则");
        configTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        configStack.Children.Add(configTitle);

        // 目录行：监控目录
        var srcLabel = new TextBlock { Margin = new Thickness(0, 0, 0, 4) };
        srcLabel.SetResourceReference(TextBlock.TextProperty, "监控文件夹");
        srcLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        configStack.Children.Add(srcLabel);

        var srcDock = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        _sourceDirBox = new TextBox { Height = ActionHeight, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLabeledBy(_sourceDirBox, srcLabel);
        _sourceDirBox.TextChanged += (_, _) => ValidatePaths();

        var srcBrowseBtn = new Button
        {
            MinWidth = 96,
            Height = ActionHeight,
            MinHeight = ActionHeight,
            Margin = new Thickness(8, 0, 0, 0),
        };
        srcBrowseBtn.SetResourceReference(ContentControl.ContentProperty, "浏览");
        srcBrowseBtn.SetResourceReference(StyleProperty, "SecondaryButton");
        srcBrowseBtn.SetResourceReference(AutomationProperties.NameProperty, "浏览监控文件夹");
        DockPanel.SetDock(srcBrowseBtn, Dock.Right);
        srcBrowseBtn.Click += (_, _) => BrowseFolder(_sourceDirBox);
        srcDock.Children.Add(srcBrowseBtn);
        srcDock.Children.Add(_sourceDirBox);
        configStack.Children.Add(srcDock);

        // 目录行：输出目录
        var outLabel = new TextBlock { Margin = new Thickness(0, 0, 0, 4) };
        outLabel.SetResourceReference(TextBlock.TextProperty, "输出目录");
        outLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        configStack.Children.Add(outLabel);

        var outDock = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        _outputDirBox = new TextBox { Height = ActionHeight, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLabeledBy(_outputDirBox, outLabel);
        _outputDirBox.TextChanged += (_, _) => ValidatePaths();

        var outBrowseBtn = new Button
        {
            MinWidth = 96,
            Height = ActionHeight,
            MinHeight = ActionHeight,
            Margin = new Thickness(8, 0, 0, 0),
        };
        outBrowseBtn.SetResourceReference(ContentControl.ContentProperty, "浏览");
        outBrowseBtn.SetResourceReference(StyleProperty, "SecondaryButton");
        outBrowseBtn.SetResourceReference(AutomationProperties.NameProperty, "浏览输出文件夹");
        DockPanel.SetDock(outBrowseBtn, Dock.Right);
        outBrowseBtn.Click += (_, _) => BrowseFolder(_outputDirBox);
        outDock.Children.Add(outBrowseBtn);
        outDock.Children.Add(_outputDirBox);
        configStack.Children.Add(outDock);

        // 路径冲突校验提示
        _conflictErrorText = new TextBlock
        {

            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = Visibility.Collapsed,
        };
        _conflictErrorText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        configStack.Children.Add(_conflictErrorText);

        // 步骤流水线开关
        var stepsTitle = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 8),
        };
        stepsTitle.SetResourceReference(TextBlock.TextProperty, "处理步骤");
        stepsTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        configStack.Children.Add(stepsTitle);

        var stepsPanel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        _extractCheck = new CheckBox
        {
            IsChecked = true,
            IsEnabled = false,
            Margin = new Thickness(0, 0, 16, 8),
        };
        _extractCheck.SetResourceReference(ContentControl.ContentProperty, "1. 解压（必选）");
        stepsPanel.Children.Add(_extractCheck);

        _convertImageCheck = new CheckBox
        {
            IsChecked = false,
            Margin = new Thickness(0, 0, 8, 8),
        };
        _convertImageCheck.SetResourceReference(ContentControl.ContentProperty, "2. 转换图片");
        var imageStep = new StackPanel { Orientation = Orientation.Horizontal };
        imageStep.Children.Add(_convertImageCheck);

        _imageFormatBox = new ComboBox
        {
            ItemsSource = WorkflowOptions.ImageTargets,
            SelectedIndex = 0,
            MinWidth = 80,
            Height = 30,
            Margin = new Thickness(0, 0, 16, 8),
        };
        _imageFormatBox.SetResourceReference(AutomationProperties.NameProperty, "图片目标格式");
        imageStep.Children.Add(_imageFormatBox);
        stepsPanel.Children.Add(imageStep);

        _convertDocCheck = new CheckBox
        {
            IsChecked = false,
            Margin = new Thickness(0, 0, 16, 8),
        };
        _convertDocCheck.SetResourceReference(ContentControl.ContentProperty, "3. 文档转 PDF");
        stepsPanel.Children.Add(_convertDocCheck);

        _organizeCheck = new CheckBox
        {
            IsChecked = false,
            Margin = new Thickness(0, 0, 16, 8),
        };
        _organizeCheck.SetResourceReference(ContentControl.ContentProperty, "4. 分类整理");
        stepsPanel.Children.Add(_organizeCheck);
        configStack.Children.Add(stepsPanel);

        _stepsHintText = new TextBlock
        {
            Text = Localization.Get(StepsHintDefault),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };
        _stepsHintText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        configStack.Children.Add(_stepsHintText);

        // 额外配置项：等待稳定秒数与最大重试次数
        var extraGrid = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        var settleLabel = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 8),
        };
        settleLabel.SetResourceReference(TextBlock.TextProperty, "等待写入完成（秒）");
        settleLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var waitSettings = new StackPanel { Orientation = Orientation.Horizontal };
        waitSettings.Children.Add(settleLabel);

        _settleBox = new TextBox
        {
            Text = "5",
            Width = 56,
            Height = 32,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 24, 8),
        };
        AutomationProperties.SetLabeledBy(_settleBox, settleLabel);
        waitSettings.Children.Add(_settleBox);
        extraGrid.Children.Add(waitSettings);

        var retryLabel = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 8),
        };
        retryLabel.SetResourceReference(TextBlock.TextProperty, "重试次数");
        retryLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var retrySettings = new StackPanel { Orientation = Orientation.Horizontal };
        retrySettings.Children.Add(retryLabel);

        _retryBox = new ComboBox
        {
            ItemsSource = Enumerable.Range(0, 6),
            SelectedIndex = 2,
            Width = 80,
            Height = 32,
            Margin = new Thickness(0, 0, 16, 8),
        };
        AutomationProperties.SetLabeledBy(_retryBox, retryLabel);
        retrySettings.Children.Add(_retryBox);
        extraGrid.Children.Add(retrySettings);
        configStack.Children.Add(extraGrid);

        // 操作按钮行
        var actionDock = new WrapPanel { Orientation = Orientation.Horizontal };
        _saveButton = new Button
        {
            MinWidth = 110,
            Height = ActionHeight,
            MinHeight = ActionHeight,
            Margin = new Thickness(0, 0, 10, 8),
        };
        _saveButton.SetResourceReference(ContentControl.ContentProperty, "保存规则");
        _saveButton.SetResourceReference(StyleProperty, "SecondaryButton");
        _saveButton.Click += (_, _) => SaveOptions();
        actionDock.Children.Add(_saveButton);

        _runManualButton = new Button
        {
            MinWidth = 140,
            Height = ActionHeight,
            MinHeight = ActionHeight,
            Margin = new Thickness(0, 0, 10, 8),
        };
        _runManualButton.SetResourceReference(ContentControl.ContentProperty, "选择压缩包运行…");
        _runManualButton.SetResourceReference(StyleProperty, "PrimaryButton");
        _runManualButton.Click += (_, _) => RunManual();
        actionDock.Children.Add(_runManualButton);

        _monitorToggleButton = new Button
        {

            MinWidth = 132,
            Height = ActionHeight,
            MinHeight = ActionHeight,
            Margin = new Thickness(0, 0, 10, 8),
        };
        _monitorToggleButton.SetResourceReference(StyleProperty, "SecondaryButton");
        _monitorToggleButton.Click += (_, _) => ToggleMonitor();
        actionDock.Children.Add(_monitorToggleButton);

        configStack.Children.Add(actionDock);
        _monitorMessage.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        configStack.Children.Add(_monitorMessage);
        stack.Children.Add(configCard);

        // 4. 工作流运行历史记录表
        var historyHeader = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        historyHeader.SetResourceReference(TextBlock.TextProperty, "运行记录");
        historyHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        stack.Children.Add(historyHeader);

        _runsGrid = new DataGrid
        {
            AutoGenerateColumns = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            CanUserAddRows = false,
            IsReadOnly = true,
            MinHeight = 160,
            MaxHeight = 320,
            ItemsSource = _coordinator.WorkflowRuns,
            Margin = new Thickness(0, 0, 0, 16),
            BorderThickness = new Thickness(1),
        };
        _runsGrid.SetResourceReference(DataGrid.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        _runsGrid.SetResourceReference(DataGrid.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");

        _runsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("任务 ID"),
            Binding = new Binding(nameof(WorkflowRunRecord.RunId)),
            Width = 96,
        });
        _runsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("源压缩包"),
            Binding = new Binding(nameof(WorkflowRunRecord.SourceArchivePath)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 140,
        });
        _runsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("状态"),
            Binding = AutomationText.DisplayBinding(nameof(WorkflowRunRecord.OverallStateText)),
            Width = 150,
        });
        _runsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("输出子目录"),
            Binding = new Binding(nameof(WorkflowRunRecord.TaskSubdirectory)),
            Width = 200,
        });

        AutomationPageGridStyle.Apply(_runsGrid);
        stack.Children.Add(_runsGrid);
        _selectedDetails = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 92, Margin = new Thickness(0, 0, 0, 12) };
        _selectedDetails.SetResourceReference(StyleProperty, "TextBoxStyle");
        _selectedDetails.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        _selectedDetails.SetResourceReference(Control.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        stack.Children.Add(_selectedDetails);

        // 状态列表刷新：200ms 轮询，只在快照变化时刷新，Loaded 起 / Unloaded 停
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _refreshTimer.Tick += (_, _) =>
        {
            try { RefreshRunsIfChanged(); }
            catch { /* 定时刷新绝不冒泡到 WPF dispatcher */ }
        };
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;

        // 加载并填充已保存选项
        LoadOptions();
        RefreshMonitorStatus();
    }

    public void RefreshPage()
    {
        ValidateSteps();
        ValidatePaths();
        RefreshRunsIfChanged();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _runsSnapshot = string.Empty;
        RefreshPage();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        Localization.LanguageChanged += OnLanguageChanged;
        OnLanguageChanged(this, EventArgs.Empty);
        _refreshTimer.Start();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        Localization.LanguageChanged -= OnLanguageChanged;
        _refreshTimer.Stop();
    }

    private void RefreshMonitorStatus()
    {
        var monitoring = _coordinator.FolderMonitor.IsStarted;
        _monitorToggleButton.Content = Localization.Get(monitoring ? "停止监控" : "开始监控");
        _monitorMessage.Text = (_configurationError ?? _coordinator.FolderMonitor.LastError) is { } error
            ? AutomationText.Detail(error)
            : Localization.T($"每个包最多解压 {AutoExtractPlanner.FormatSize(_loadedOptions.MaxExpandedBytes)}。失败或取消后可在任务列表重试。");
    }

    private void RefreshRunsIfChanged()
    {
        RefreshMonitorStatus();
        if (_runsGrid.SelectedItem is WorkflowRunRecord selected)
            _selectedDetails.Text = string.Join(Environment.NewLine, selected.Steps.Select(step =>
                $"{Localization.Get(step.Name)} · {AutomationText.Detail(step.StateText)} {AutomationText.Detail(step.ErrorMessage)}".TrimEnd())
                .Append(AutomationText.Detail(selected.ErrorMessage)).Where(text => text.Length > 0));
        else
            _selectedDetails.Clear();
        var snapshot = BuildRunsSnapshot();
        if (string.Equals(snapshot, _runsSnapshot, StringComparison.Ordinal)) return;
        _runsSnapshot = snapshot;
        RefreshGridKeepingSelection(_runsGrid);
    }

    private string BuildRunsSnapshot()
        => string.Join(
            "|",
            _coordinator.WorkflowRuns.Select(run =>
                $"{run.RunId}:{(int)run.OverallState}:{run.OverallStateText}:{run.OverallProgress:F3}:{run.ErrorMessage}"));

    /// <summary>刷新列表但保留用户当前选中行与滚动位置；不重建控件。</summary>
    private static void RefreshGridKeepingSelection(DataGrid grid)
    {
        var selected = grid.SelectedItem;
        var scroll = FindScrollViewer(grid);
        var offset = scroll?.VerticalOffset ?? 0;

        grid.Items.Refresh();

        if (selected is not null && grid.Items.Contains(selected))
        {
            grid.SelectedItem = selected;
            try { grid.ScrollIntoView(selected); } catch { }
        }

        scroll?.ScrollToVerticalOffset(offset);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }

    private bool ValidatePaths()
    {
        var src = _sourceDirBox.Text;
        var dest = _outputDirBox.Text;

        try
        {
            if (!string.IsNullOrWhiteSpace(src) && !string.IsNullOrWhiteSpace(dest)
                && OutputLockRegistry.PathsConflict(src, dest))
            {
                _conflictErrorText.Text = Localization.Get("监控文件夹和输出目录不能相同，也不能互相包含。");
                _conflictErrorText.Visibility = Visibility.Visible;
                return false;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            _conflictErrorText.Text = Localization.Get("目录格式无效。") + " " + ex.Message;
            _conflictErrorText.Visibility = Visibility.Visible;
            return false;
        }

        _conflictErrorText.Visibility = Visibility.Collapsed;
        return true;
    }

    /// <summary>
    /// 解压是工作流的必选步骤：不允许通过关闭步骤把流程变成空流程。
    /// Core 的 <see cref="WorkflowOptions.Validate"/> 同样要求 EnableExtract。
    /// </summary>
    private bool ValidateSteps()
    {
        if (_extractCheck.IsChecked != true)
        {
            _extractCheck.IsChecked = true;
            _stepsHintText.Text = Localization.Get("解压是必选步骤，已自动恢复。");
            return false;
        }

        _stepsHintText.Text = Localization.Get(StepsHintDefault);
        return true;
    }

    internal WorkflowOptions BuildOptions()
    {
        if (!int.TryParse(_settleBox.Text, out var settle) || settle is < 1 or > 600)
            throw new ArgumentException(Localization.Get("等待时间应为 1 到 600 秒。"));

        var retries = _retryBox.SelectedIndex;

        return _loadedOptions with
        {
            SourceDirectory = _sourceDirBox.Text.Trim(),
            OutputDirectory = _outputDirBox.Text.Trim(),
            EnableExtract = true, // 解压必选：空流程被禁止
            EnableConvertImages = _convertImageCheck.IsChecked == true,
            TargetImageFormat = _imageFormatBox.SelectedItem?.ToString() ?? "jpg",
            EnableConvertDocsToPdf = _convertDocCheck.IsChecked == true,
            EnableSmartOrganize = _organizeCheck.IsChecked == true,
            SettleSeconds = settle,
            MaxRetries = retries,
        };
    }

    private void LoadOptions()
    {
        try
        {
            var opts = WorkflowStore.LoadOptions();
            _loadedOptions = opts;
            _configurationError = _coordinator.ConfigurationError;
            _sourceDirBox.Text = opts.SourceDirectory;
            _outputDirBox.Text = opts.OutputDirectory;
            _convertImageCheck.IsChecked = opts.EnableConvertImages;
            _imageFormatBox.SelectedItem = string.Equals(opts.TargetImageFormat, "jpeg", StringComparison.OrdinalIgnoreCase)
                ? "jpg" : opts.TargetImageFormat?.ToLowerInvariant();
            _convertDocCheck.IsChecked = opts.EnableConvertDocsToPdf;
            _organizeCheck.IsChecked = opts.EnableSmartOrganize;
            _settleBox.Text = Math.Clamp(opts.SettleSeconds, 1, 600).ToString();
            _retryBox.SelectedIndex = Math.Clamp(opts.MaxRetries, 0, 5);
        }
        catch (Exception ex)
        {
            _configurationError = "无法加载工作流规则。" + ex.Message;
        }
    }

    private bool ValidateForm()
    {
        if (ValidateSteps() && ValidatePaths()) return true;
        var message = _conflictErrorText.Visibility == Visibility.Visible ? _conflictErrorText.Text : _stepsHintText.Text;
        MessageBox.Show(message, Localization.Get("配置错误"), MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void SaveOptions()
    {
        try
        {
            if (!ValidateForm()) return;

            var opts = BuildOptions();
            WorkflowStore.SaveOptions(opts);
            _coordinator.FolderMonitor.UpdateOptions(opts);
            _loadedOptions = opts;
            _configurationError = null;
            RefreshMonitorStatus();
            MessageBox.Show(Localization.Get("工作流规则已保存。"), Localization.Get("工作流规则"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Localization.Get("保存工作流规则失败。") + " " + AutomationText.Detail(ex.Message), Localization.Get("错误"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ToggleMonitor()
    {
        try
        {
            if (_coordinator.FolderMonitor.IsStarted)
            {
                _coordinator.FolderMonitor.Stop();
                RefreshMonitorStatus();
                return;
            }

            if (!ValidateForm()) return;

            var opts = BuildOptions();
            _coordinator.FolderMonitor.UpdateOptions(opts);
            _coordinator.FolderMonitor.Start();
            RefreshMonitorStatus();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Localization.Get("目录监控操作失败。") + " " + AutomationText.Detail(ex.Message), Localization.Get("错误"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RunManual()
    {
        try
        {
            if (!ValidateForm()) return;

            var dlg = new OpenFileDialog
            {
                Title = Localization.Get("选择要处理的压缩包"),
                Filter = Localization.Get("压缩包文件") + "|*.zip;*.7z;*.rar;*.tar;*.tar.gz;*.tgz|" + Localization.Get("所有文件") + "|*.*",
            };

            if (dlg.ShowDialog() != true)
            {

                RefreshMonitorStatus();
                return;
            }

            var opts = BuildOptions();
            _coordinator.EnqueueManualWorkflowRun(dlg.FileName, opts);
            RefreshRunsIfChanged();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Localization.Get("无法添加工作流。") + " " + AutomationText.Detail(ex.Message), Localization.Get("执行失败"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BrowseFolder(TextBox target)
    {
        try
        {
            var dialog = new OpenFolderDialog
            {
                Title = Localization.Get("选择工作流目录"),
            };
            if (dialog.ShowDialog() == true)
            {
                target.Text = dialog.FolderName;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(Localization.Get("选择目录失败。") + " " + AutomationText.Detail(ex.Message), Localization.Get("错误"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RefreshMonitorStatus();
        }
    }
}
