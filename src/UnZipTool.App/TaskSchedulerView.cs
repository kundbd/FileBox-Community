using System.Globalization;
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
using UnZipTool.Core.Models;
using UnZipTool.Core.IO;
using UnZipTool.Core.Scheduling;

namespace UnZipTool.App;

/// <summary>
/// 「任务调度」独立页面控件。
/// 跨模式多任务并发队列（解压、压缩、图片转换、文档转 PDF）。
///
/// 列表刷新：<see cref="ScheduledTaskItem"/> 未实现 INotifyPropertyChanged，
/// 页面在 Loaded 时启动 200ms <see cref="DispatcherTimer"/> 刷新状态列；
/// 仅在状态快照变化时执行 <c>Items.Refresh()</c>，并保留选中行 / 滚动位置，
/// 不重建控件。Unloaded 停表。
/// </summary>
public sealed class TaskSchedulerView : UserControl
{
    private const double ActionHeight = 44;

    private const string SchedulerHint =
        "暂停会等当前文件或步骤完成。取消后，请等任务停止再重试。";

    private readonly bool _isInline;
    private TextBox _selectedDetails = null!;
    private readonly AutomationCoordinator _coordinator;

    private readonly ComboBox _concurrencyBox;
    private readonly TextBlock _concurrencyFormulaText;
    private readonly TextBlock _runningStatusText;
    private readonly Button _addExtractBtn;
    private readonly Button _addCompressBtn;
    private readonly Button _addImageBtn;
    private readonly Button _addDocBtn;
    private readonly Button _pauseBtn;
    private readonly Button _resumeBtn;
    private readonly Button _cancelBtn;
    private readonly Button _retryBtn;
    private readonly DataGrid _tasksGrid;
    private readonly DispatcherTimer _refreshTimer;

    private string _tasksSnapshot = string.Empty;

    public Action? RequestHide { get; set; }

    public TaskSchedulerView(AutomationCoordinator coordinator, bool isInline = true)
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

        // 1. 标题
        var titlePanel = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        var heading = new TextBlock
        {
            FontSize = isInline ? 32 : 22,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = isInline ? FontWeights.Light : FontWeights.SemiBold,
        };
        heading.SetResourceReference(TextBlock.TextProperty, "任务调度");
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        titlePanel.Children.Add(heading);

        var subtitle = new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        subtitle.SetResourceReference(TextBlock.TextProperty, "可同时处理多个任务，源文件和已有结果会保留。");
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        titlePanel.Children.Add(subtitle);
        stack.Children.Add(titlePanel);

        // 3. 并发设置卡片
        var settingsCard = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 16, 20, 18),
            Margin = new Thickness(0, 0, 0, 20),
        };
        settingsCard.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        settingsCard.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        settingsCard.SetResourceReference(Border.CornerRadiusProperty, "WorkspaceCardRadius");

        var settingsStack = new StackPanel();
        settingsCard.Child = settingsStack;

        var settingsTitle = new TextBlock
        {
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12),
        };
        settingsTitle.SetResourceReference(TextBlock.TextProperty, "队列设置");
        settingsTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        settingsStack.Children.Add(settingsTitle);

        var concPanel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var concLabel = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 8),
        };
        concLabel.SetResourceReference(TextBlock.TextProperty, "同时运行的任务数");
        concLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        concPanel.Children.Add(concLabel);

        _concurrencyBox = new ComboBox
        {
            Width = 96,
            Height = 32,
            Margin = new Thickness(0, 0, 16, 8),
        };

        var minC = TaskConcurrencyPolicy.MinConcurrency;
        var maxC = TaskConcurrencyPolicy.MaxConcurrency;
        for (var c = minC; c <= maxC; c++)
        {
            _concurrencyBox.Items.Add(c);
        }
        _concurrencyBox.SelectedIndex = Math.Clamp(_coordinator.Scheduler.ConcurrencyLimit - minC, 0, maxC - minC);
        _concurrencyBox.SelectionChanged += (_, _) =>
        {
            try
            {
                if (_concurrencyBox.SelectedIndex >= 0)
                {
                    var val = _concurrencyBox.SelectedIndex + minC;
                    _coordinator.Scheduler.ConcurrencyLimit = val;
                }
            }
            catch (Exception ex)
            {
                Friendly(Localization.Get("设置并发度失败。") + " " + AutomationText.Detail(ex.Message), "错误");
            }
        };
        AutomationProperties.SetLabeledBy(_concurrencyBox, concLabel);
        concPanel.Children.Add(_concurrencyBox);

        _concurrencyFormulaText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        _concurrencyFormulaText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        concPanel.Children.Add(_concurrencyFormulaText);
        settingsStack.Children.Add(concPanel);

        _runningStatusText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 14),
        };
        _runningStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        settingsStack.Children.Add(_runningStatusText);

        // 快速添加跨模式任务按钮组
        var quickAddTitle = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        quickAddTitle.SetResourceReference(TextBlock.TextProperty, "添加任务");
        quickAddTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        settingsStack.Children.Add(quickAddTitle);

        var quickHint = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        quickHint.SetResourceReference(TextBlock.TextProperty, SchedulerHint);
        quickHint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        settingsStack.Children.Add(quickHint);

        var buttonBar = new WrapPanel { Orientation = Orientation.Horizontal };
        _addExtractBtn = MakeActionButton("+ 添加解压任务");
        _addExtractBtn.Click += (_, _) => RunGuarded(AddExtractTask);
        buttonBar.Children.Add(_addExtractBtn);

        _addCompressBtn = MakeActionButton("+ 添加压缩任务（zip）");
        _addCompressBtn.Click += (_, _) => RunGuarded(() => AddCompressTask(separate: false));
        buttonBar.Children.Add(_addCompressBtn);
        var separate = MakeActionButton("+ 逐个压缩为 ZIP");
        separate.Click += (_, _) => RunGuarded(() => AddCompressTask(separate: true));
        buttonBar.Children.Add(separate);

        _addImageBtn = MakeActionButton("+ 添加图片转换（jpg）");
        _addImageBtn.Click += (_, _) => RunGuarded(AddImageTask);
        buttonBar.Children.Add(_addImageBtn);

        _addDocBtn = MakeActionButton("+ 添加文档转 PDF");
        _addDocBtn.Click += (_, _) => RunGuarded(AddDocTask);
        buttonBar.Children.Add(_addDocBtn);

        settingsStack.Children.Add(buttonBar);
        stack.Children.Add(settingsCard);

        // 4. 任务列表
        var tasksHeader = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        tasksHeader.SetResourceReference(TextBlock.TextProperty, "任务列表");
        tasksHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        stack.Children.Add(tasksHeader);

        _tasksGrid = new DataGrid
        {
            AutoGenerateColumns = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            CanUserAddRows = false,
            IsReadOnly = true,
            MinHeight = 180,
            MaxHeight = 360,
            ItemsSource = _coordinator.ScheduledTasks,
            Margin = new Thickness(0, 0, 0, 16),
            BorderThickness = new Thickness(1),
        };
        _tasksGrid.SetResourceReference(DataGrid.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        _tasksGrid.SetResourceReference(DataGrid.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");

        _tasksGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "ID",
            Binding = new Binding(nameof(ScheduledTaskItem.Id)),
            Width = 96,
        });
        _tasksGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("类型"),
            Binding = AutomationText.DisplayBinding("Input.Kind"),
            Width = 122,
        });
        _tasksGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("任务名称"),
            Binding = AutomationText.DisplayBinding(nameof(ScheduledTaskItem.Input)),
            SortMemberPath = nameof(ScheduledTaskItem.Name),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 140,
        });
        _tasksGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("状态"),
            Binding = AutomationText.DisplayBinding(nameof(ScheduledTaskItem.StateText)),
            Width = 170,
        });
        _tasksGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("进度"),
            Binding = new Binding(nameof(ScheduledTaskItem.Progress)) { StringFormat = "{0:P0}" },
            Width = 88,
        });
        _tasksGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("重试"),
            Binding = new Binding(nameof(ScheduledTaskItem.RetryCount)),
            Width = 76,
        });
        _tasksGrid.Columns.Add(new DataGridTextColumn
        {
            Header = AutomationText.Header("输出目标"),
            Binding = new Binding("Input.DestinationPath"),
            Width = 190,
        });

        AutomationPageGridStyle.Apply(_tasksGrid);
        stack.Children.Add(_tasksGrid);
        _selectedDetails = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 92, Margin = new Thickness(0, 0, 0, 12) };
        _selectedDetails.SetResourceReference(StyleProperty, "TextBoxStyle");
        _selectedDetails.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        _selectedDetails.SetResourceReference(Control.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        stack.Children.Add(_selectedDetails);

        var taskActionPanel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        _pauseBtn = MakeActionButton("暂停选定任务");
        _pauseBtn.Click += (_, _) => RunGuarded(() => WithSelectedTask(
            item =>
            {
                _coordinator.Scheduler.RequestPause(item.Id);
                RefreshTasksIfChanged();
            }));
        taskActionPanel.Children.Add(_pauseBtn);

        _resumeBtn = MakeActionButton("继续选定任务");
        _resumeBtn.Click += (_, _) => RunGuarded(() => WithSelectedTask(
            item =>
            {
                _coordinator.Scheduler.Resume(item.Id);
                RefreshTasksIfChanged();
            }));
        taskActionPanel.Children.Add(_resumeBtn);

        _cancelBtn = MakeActionButton("取消选定任务");
        _cancelBtn.Click += (_, _) => RunGuarded(() => WithSelectedTask(
            item =>
            {
                _coordinator.Scheduler.Cancel(item.Id);
                RefreshTasksIfChanged();
            }));
        taskActionPanel.Children.Add(_cancelBtn);

        _retryBtn = MakeActionButton("重试选定任务");
        _retryBtn.Click += async (_, _) =>
        {
            try
            {

                if (_tasksGrid.SelectedItem is not ScheduledTaskItem item)
                {
                    Friendly(Localization.Get("请先选择任务。"), "未选择任务");
                    return;
                }

                // 有限重试：达到上限时给出明确提示，不把异常抛给 WPF。
                var maximum = item.WorkflowOptions?.MaxRetries ?? 2;
                if (item.RetryCount >= maximum)
                {
                    Friendly(Localization.T($"已达到重试上限（{maximum} 次）。"), "重试上限");
                    return;
                }

                await _coordinator.Scheduler.RetryAsync(item.Id);
                RefreshTasksIfChanged();
            }
            catch (Exception ex)
            {
                Friendly(Localization.Get("重试失败。") + " " + AutomationText.Detail(ex.Message), "执行失败");
            }
        };
        taskActionPanel.Children.Add(_retryBtn);

        stack.Children.Add(taskActionPanel);

        // 状态列表刷新：200ms 轮询，Loaded 起 / Unloaded 停
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _refreshTimer.Tick += (_, _) =>
        {
            try { RefreshTasksIfChanged(); }
            catch { /* 定时刷新绝不冒泡到 WPF dispatcher */ }
        };
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;

        RefreshPage();
    }

    public void RefreshPage()
    {
        _concurrencyFormulaText.Text = Localization.T($"本机 {TaskConcurrencyPolicy.SystemCpuCount} 核，建议 {TaskConcurrencyPolicy.DefaultConcurrency}，可选 {TaskConcurrencyPolicy.MinConcurrency}–{TaskConcurrencyPolicy.MaxConcurrency}");
        RefreshTasksIfChanged();
    }

    private Button MakeActionButton(string content)
    {
        var button = new Button
        {
            Height = ActionHeight,
            MinHeight = ActionHeight,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(0, 0, 10, 8),
        };
        button.SetResourceReference(ContentControl.ContentProperty, content);
        button.SetResourceReference(StyleProperty, "SecondaryButton");
        return button;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        Localization.LanguageChanged += OnLanguageChanged;
        OnLanguageChanged(this, EventArgs.Empty);
        _refreshTimer.Start();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _tasksSnapshot = string.Empty;
        RefreshPage();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        Localization.LanguageChanged -= OnLanguageChanged;
        _refreshTimer.Stop();
    }

    private void UpdateRunningStatus()
        => _runningStatusText.Text =
            Localization.T($"运行中 {_coordinator.Scheduler.RunningTaskCount} · 共 {_coordinator.Scheduler.Tasks.Count} 项");

    private void RefreshTasksIfChanged()
    {
        UpdateRunningStatus();
        if (_tasksGrid.SelectedItem is ScheduledTaskItem selected)
            _selectedDetails.Text = string.Join(Environment.NewLine, new[]
            {
                AutomationText.Detail(selected.StateText),
                AutomationText.Detail(selected.ErrorMessage),
                selected.Input.DestinationPath,
            }.Where(text => text.Length > 0));
        else
            _selectedDetails.Clear();
        var snapshot = BuildTasksSnapshot();
        if (string.Equals(snapshot, _tasksSnapshot, StringComparison.Ordinal)) return;
        _tasksSnapshot = snapshot;
        RefreshGridKeepingSelection(_tasksGrid);
    }

    private string BuildTasksSnapshot()
        => string.Join(
            "|",
            _coordinator.ScheduledTasks.Select(task =>
                $"{task.Id}:{(int)task.State}:{task.StateText}:{task.Progress:F3}:{task.RetryCount}:{task.ErrorMessage}"));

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

    private static void Friendly(string message, string title)
        => MessageBox.Show(message, Localization.Get(title), MessageBoxButton.OK, MessageBoxImage.Information);

    /// <summary>按钮事件统一护栏：任何异常都不允许漏给 WPF dispatcher。</summary>
    private static void RunGuarded(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Friendly(Localization.Get("操作失败。") + " " + AutomationText.Detail(ex.Message), "错误");
        }
    }

    private void WithSelectedTask(Action<ScheduledTaskItem> action)
    {
        if (_tasksGrid.SelectedItem is not ScheduledTaskItem item)
        {
            Friendly(Localization.Get("请先选择任务。"), "未选择任务");
            return;
        }
        action(item);
    }

    private static string NewGuidSuffix() => Guid.NewGuid().ToString("D");

    private void AddExtractTask()
    {

        var dlg = new OpenFileDialog
        {
            Title = Localization.Get("选择待解压的文件"),
            Multiselect = true,
            Filter = Localization.Get("压缩包") + "|*.zip;*.7z;*.rar;*.tar;*.tar.gz;*.tgz;*.bz2;*.xz;*.001|" + Localization.Get("所有文件") + "|*.*",
        };
        if (dlg.ShowDialog() != true) { UpdateRunningStatus(); return; }

        foreach (var file in dlg.FileNames.Select(ArchiveInput.GetFirstVolumePath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var destination = Path.Combine(Path.GetDirectoryName(file)!,
                $"{ArchiveInput.GetArchiveBaseName(file)}_extracted_{Guid.NewGuid().ToString("N")[..8]}");
            var snapshot = new TaskInputSnapshot(ScheduledTaskKind.Extract, [file], destination);
            var item = new ScheduledTaskItem(NewGuidSuffix(), AutomationText.TaskName(snapshot), snapshot);
            _coordinator.Scheduler.Enqueue(item);
        }
        RefreshTasksIfChanged();
    }

    private void AddCompressTask(bool separate)
    {

        var dlg = new OpenFileDialog
        {
            Title = Localization.Get("选择要压缩的文件"),
            Multiselect = true,
            Filter = Localization.Get("所有文件") + "|*.*",
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) { UpdateRunningStatus(); return; }

        foreach (var task in CreateCompressionTasks(dlg.FileNames, separate))
            _coordinator.Scheduler.Enqueue(task);
        RefreshTasksIfChanged();
    }

    internal static IEnumerable<ScheduledTaskItem> CreateCompressionTasks(string[] paths, bool separate)
    {
        if (paths.Length == 0) yield break;
        IEnumerable<string[]> groups = separate ? paths.Select(path => new[] { path }) : [paths];
        foreach (var group in groups)
        {
            var parent = Path.GetDirectoryName(group[0])!;
            var stem = group.Length == 1 ? Path.GetFileName(group[0]) : "Archive";
            var target = Path.Combine(parent, stem + ".zip");
            if (File.Exists(target) || Directory.Exists(target))
                target = Path.Combine(parent, $"{stem}_{Guid.NewGuid().ToString("N")[..8]}.zip");
            var input = new TaskInputSnapshot(ScheduledTaskKind.Compress, group, target,
                new Dictionary<string, string>
                {
                    ["Format"] = nameof(ArchiveWriteFormat.Zip),
                    ["Level"] = nameof(ArchiveCompressionLevel.Normal)
                });
            yield return new ScheduledTaskItem(NewGuidSuffix(),
                AutomationText.TaskName(input), input);
        }
    }

    private void AddImageTask()
    {

        var dlg = new OpenFileDialog
        {
            Title = Localization.Get("选择要转换的图片"),
            Multiselect = true,
            Filter = Localization.Get("图片文件") + "|" + string.Join(";", ImageFormats.ReadableExtensions.Select(x => "*" + x)) + "|" + Localization.Get("所有文件") + "|*.*",
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) { UpdateRunningStatus(); return; }

        var outFolder = Path.Combine(
            Path.GetDirectoryName(dlg.FileNames[0])!,
            $"converted_images_{NewGuidSuffix()}");
        // 图片默认转 jpg。
        var snapshot = new TaskInputSnapshot(
            ScheduledTaskKind.ConvertImage,
            dlg.FileNames,
            outFolder,
            new Dictionary<string, string> { ["TargetFormat"] = "jpg" });
        var item = new ScheduledTaskItem(Guid.NewGuid().ToString("D"), AutomationText.TaskName(snapshot), snapshot);
        _coordinator.Scheduler.Enqueue(item);
        RefreshTasksIfChanged();
    }

    private void AddDocTask()
    {

        var dlg = new OpenFileDialog
        {
            Title = Localization.Get("选择要转为 PDF 的文档"),
            Multiselect = true,
            Filter = Localization.Get("文档文件") + "|*.docx;*.doc;*.xlsx;*.pptx;*.txt|" + Localization.Get("所有文件") + "|*.*",
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) { UpdateRunningStatus(); return; }

        var outFolder = Path.Combine(
            Path.GetDirectoryName(dlg.FileNames[0])!,
            $"converted_pdf_{NewGuidSuffix()}");
        var snapshot = new TaskInputSnapshot(ScheduledTaskKind.ConvertDocument, dlg.FileNames, outFolder);
        var item = new ScheduledTaskItem(Guid.NewGuid().ToString("D"), AutomationText.TaskName(snapshot), snapshot);
        _coordinator.Scheduler.Enqueue(item);
        RefreshTasksIfChanged();
    }
}

// Core task records keep their original text for logs. Convert only the display
// value, including when a user changes language while a job is still running.
internal static class AutomationText
{
    private sealed class DisplayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
        {
            TaskInputSnapshot input => TaskName(input),
            ScheduledTaskKind kind => Kind(kind),
            string text => Detail(text),
            _ => string.Empty,
        };

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    private static readonly DisplayConverter Converter = new();

    internal static Binding DisplayBinding(string path) => new(path) { Converter = Converter };

    internal static TextBlock Header(string key)
    {
        var header = new TextBlock();
        header.SetResourceReference(TextBlock.TextProperty, key);
        return header;
    }

    private static string Kind(ScheduledTaskKind kind) => Localization.Get(kind switch
    {
        ScheduledTaskKind.Extract => "解压",
        ScheduledTaskKind.Compress => "压缩",
        ScheduledTaskKind.ConvertImage => "图片转换",
        ScheduledTaskKind.ConvertDocument => "文档转 PDF",
        ScheduledTaskKind.Workflow => "工作流",
        _ => kind.ToString(),
    });

    internal static string TaskName(TaskInputSnapshot input)
    {
        var subject = input.Kind switch
        {
            ScheduledTaskKind.Compress => Path.GetFileName(input.DestinationPath),
            ScheduledTaskKind.ConvertImage => Localization.T($"图片转 JPG（{input.SourcePaths.Count}）"),
            ScheduledTaskKind.ConvertDocument => Localization.T($"文档转 PDF（{input.SourcePaths.Count}）"),
            _ => Path.GetFileName(input.SourcePaths.FirstOrDefault()),
        };
        return input.Kind is ScheduledTaskKind.ConvertImage or ScheduledTaskKind.ConvertDocument
            ? subject ?? string.Empty : $"{Kind(input.Kind)} · {subject}";
    }

    // Only translate known application messages. The variable portion may be
    // an arbitrary user file name, including braces or non-Latin characters.
    private static readonly string[] DiagnosticTemplates =
    [
        "暂时无法处理 {0}。",
        "无法读取 {0}，请检查文件内容。",
        "无法替换 {0}，请检查文件权限和占用情况。",
        "解压 {0} 失败。",
        "跳过 {0}。",
        "已解压 {0}，但处理记录保存失败，本轮已停止。",
        "解压内容超过本次操作设定的 {0} 字节安全上限，已停止。",
        "「{0}」不是有效的压缩包，或分卷不完整。请确认全部卷都在同一个文件夹里。",
        "「{0}」不是有效的压缩包，或文件已损坏不完整。",
        "退出码 {0}",
    ];

    internal static string Detail(string? message) => TranslateDetail(message, 0);

    private static string TranslateDetail(string? message, int depth)
    {
        if (string.IsNullOrEmpty(message)) return string.Empty;
        if (depth >= 4 || Localization.Current.Name == "zh-CN" || Path.IsPathFullyQualified(message)) return message;
        var translated = Localization.Get(message);
        if (translated != message) return translated;

        // FileBox can nest a diagnostic after a short sentence. Leave opaque
        // operating-system errors intact and never treat them as format strings.
        string WithDetail(string caption, int end) => end == message.Length
            ? caption : caption + " " + TranslateDetail(message[end..], depth + 1);

        foreach (var template in DiagnosticTemplates)
        {
            var start = template.IndexOf("{0}", StringComparison.Ordinal);
            if (!message.AsSpan().StartsWith(template.AsSpan(0, start), StringComparison.Ordinal)) continue;
            var suffix = template[(start + 3)..];
            var end = suffix.Length == 0 ? message.Length : message.IndexOf(suffix, start, StringComparison.Ordinal);
            if (end <= start) continue;
            return WithDetail(Localization.Format(template, message[start..end]), end + suffix.Length);
        }

        var split = message.IndexOfAny(['。', '：']);
        if (split < 0 || split == message.Length - 1) return message;
        var prefix = message[..(split + 1)];
        var caption = Localization.Get(prefix);
        return caption == prefix ? message : WithDetail(caption, split + 1);
    }
}
