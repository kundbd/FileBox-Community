using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using UnZipTool.Core.Automation;
using UnZipTool.App.ViewModels;

namespace UnZipTool.App;

/// <summary>
/// 「智能解压」可复用视图控件：
/// 清简主题下作为主窗口内独立内容页（isInline = true）；
/// 其他主题下由 AutoExtractWindow 包装（isInline = false）。
/// </summary>
public sealed class AutoExtractView : UserControl
{
    private readonly bool _isInline;
    private readonly CheckBox _enableCheckBox;
    private readonly TextBox _sourceBox;
    private readonly TextBox _outputBox;
    private readonly ComboBox _scheduleBox;
    private readonly Button _runNowButton;
    private readonly Button _logButton;
    private readonly Button? _closeButton;
    private readonly TextBlock _statusText = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 14, 0, 0),
        FontSize = 13,
    };

    private bool _suppressAutoExtract;
    private CancellationTokenSource? _manual;
    private bool _updatingSchedule;
    private string? _configurationError;
    private AutoExtractOptions _options = AutoExtractOptions.Empty;
    private readonly TextBlock _limitNote;
    private readonly TextBlock _settleNote;
    private readonly Button _refreshButton;
    private readonly Button _resetButton;
    private int _dailyHour = 12;
    internal delegate (ScheduledTaskManager.Status Status, string? Error, string? Next) ScheduleOperation(Func<string?>? change);
    private readonly ScheduleOperation _scheduleOperation;
    private Func<string>? _statusMessage;

    internal Action? RequestHide { get; set; }
    internal Action? RequestClose { get; set; }

    private static readonly (string Text, AutoExtractSchedule Value)[] ScheduleChoices =
    [
        ("每小时", AutoExtractSchedule.Hourly),
        ("每 6 小时", AutoExtractSchedule.EverySixHours),
        ("每天 {0:D2}:00", AutoExtractSchedule.Daily),
        ("每次登录后", AutoExtractSchedule.AtLogon),
    ];

    public AutoExtractView(bool isInline = true)
        : this(isInline, ChangeAndReadSchedule) { }

    private static (ScheduledTaskManager.Status, string?, string?) ChangeAndReadSchedule(Func<string?>? change)
    {
        var error = change?.Invoke();
        var status = ScheduledTaskManager.Query(Environment.ProcessPath);
        return (status, error, status.State == ScheduledTaskManager.Registration.Enabled
            ? ScheduledTaskManager.TryGetNextRunTime() : null);
    }

    internal AutoExtractView(bool isInline, ScheduleOperation scheduleOperation)
    {
        _scheduleOperation = scheduleOperation;
        _isInline = isInline;
        // The ModernWpf scrollbar transition can target a missing background
        // when the content starts or stops overflowing during a resize.
        Resources[typeof(ScrollBar)] = new Style(typeof(ScrollBar));
        Loaded += async (_, _) =>
        {
            Localization.LanguageChanged += OnLanguageChanged;
            OnLanguageChanged(this, EventArgs.Empty);
            await RefreshScheduleAsync();
        };
        Unloaded += (_, _) => Localization.LanguageChanged -= OnLanguageChanged;

        if (isInline)
        {
            SetResourceReference(BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        }
        else
        {
            Margin = new Thickness(24, 20, 24, 16);
        }

        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        Content = scrollViewer;

        var root = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 16),
            MaxWidth = isInline ? 960d : double.PositiveInfinity,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        scrollViewer.Content = root;

        // 标题
        var heading = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = isInline ? 32 : 20,
            FontWeight = isInline ? FontWeights.Light : FontWeights.SemiBold,
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        heading.SetResourceReference(TextBlock.TextProperty, "智能解压");
        root.Children.Add(heading);

        // 说明
        var summary = new TextBlock
        {
            FontSize = isInline ? 16 : 13,
            Margin = new Thickness(0, 8, 0, isInline ? 16 : 12),
            TextWrapping = TextWrapping.Wrap,
        };
        summary.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        summary.SetResourceReference(TextBlock.TextProperty, "按计划检查指定文件夹，自动解压新压缩包。");
        root.Children.Add(summary);

        // 细线分割
        var divider = new Border
        {
            Height = 1,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(0, 0, 0, isInline ? 20 : 14),
        };
        divider.SetResourceReference(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        root.Children.Add(divider);

        // 启用开关 CheckBox
        _enableCheckBox = new CheckBox
        {
            Name = "AutoExtractEnableCheckBox",
            Margin = new Thickness(0, 0, 0, isInline ? 16 : 12),
        };
        var checkLabel = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
        };
        checkLabel.SetResourceReference(TextBlock.TextProperty, "启用智能解压");
        _enableCheckBox.Content = checkLabel;
        _enableCheckBox.Checked += AutoExtract_Changed;
        _enableCheckBox.Unchecked += AutoExtract_Changed;
        root.Children.Add(_enableCheckBox);

        // 输入与选项 Grid
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(grid);

        // 行 0：监控文件夹
        var sourceLabel = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
            FontSize = 13,
        };
        sourceLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        sourceLabel.SetResourceReference(TextBlock.TextProperty, "监控文件夹");
        Grid.SetRow(sourceLabel, 0);
        Grid.SetColumn(sourceLabel, 0);
        grid.Children.Add(sourceLabel);

        _sourceBox = new TextBox
        {
            Name = "AutoExtractSourceBox",
            Height = 44,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            Padding = new Thickness(10, 0, 10, 0),
            FontSize = 13,
        };
        _sourceBox.SetResourceReference(Control.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        _sourceBox.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        _sourceBox.SetResourceReference(Control.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        _sourceBox.LostKeyboardFocus += AutoExtractField_Changed;
        Grid.SetRow(_sourceBox, 0);
        Grid.SetColumn(_sourceBox, 1);
        grid.Children.Add(_sourceBox);

        var browseSourceBtn = new Button
        {
            Height = 44,
            MinWidth = 76,
            Padding = new Thickness(14, 0, 14, 0),
        };
        var browseSourceText = new TextBlock();
        browseSourceText.SetResourceReference(TextBlock.TextProperty, "浏览");
        browseSourceBtn.Content = browseSourceText;
        browseSourceBtn.Click += BrowseAutoExtractSource_Click;
        Grid.SetRow(browseSourceBtn, 0);
        Grid.SetColumn(browseSourceBtn, 2);
        grid.Children.Add(browseSourceBtn);

        // 行 1：解压到
        var outputLabel = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 12, 14, 0),
            FontSize = 13,
        };
        outputLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        outputLabel.SetResourceReference(TextBlock.TextProperty, "解压到");
        Grid.SetRow(outputLabel, 1);
        Grid.SetColumn(outputLabel, 0);
        grid.Children.Add(outputLabel);

        _outputBox = new TextBox
        {
            Name = "AutoExtractOutputBox",
            Height = 44,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 12, 10, 0),
            Padding = new Thickness(10, 0, 10, 0),
            FontSize = 13,
        };
        _outputBox.SetResourceReference(Control.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        _outputBox.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        _outputBox.SetResourceReference(Control.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        _outputBox.LostKeyboardFocus += AutoExtractField_Changed;
        Grid.SetRow(_outputBox, 1);
        Grid.SetColumn(_outputBox, 1);
        grid.Children.Add(_outputBox);

        var browseOutputBtn = new Button
        {
            Height = 44,
            MinWidth = 76,
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(14, 0, 14, 0),
        };
        var browseOutputText = new TextBlock();
        browseOutputText.SetResourceReference(TextBlock.TextProperty, "浏览");
        browseOutputBtn.Content = browseOutputText;
        browseOutputBtn.Click += BrowseAutoExtractOutput_Click;
        Grid.SetRow(browseOutputBtn, 1);
        Grid.SetColumn(browseOutputBtn, 2);
        grid.Children.Add(browseOutputBtn);

        // 行 2：运行频率
        var scheduleLabel = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 12, 14, 0),
            FontSize = 13,
        };
        scheduleLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        scheduleLabel.SetResourceReference(TextBlock.TextProperty, "运行频率");
        Grid.SetRow(scheduleLabel, 2);
        Grid.SetColumn(scheduleLabel, 0);
        grid.Children.Add(scheduleLabel);

        _scheduleBox = new ComboBox
        {
            Name = "AutoExtractScheduleBox",
            Height = 44,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 12, 10, 0),
            FontSize = 13,
        };
        _scheduleBox.SelectionChanged += AutoExtractField_Changed;
        Grid.SetRow(_scheduleBox, 2);
        Grid.SetColumn(_scheduleBox, 1);
        Grid.SetColumnSpan(_scheduleBox, 2);
        grid.Children.Add(_scheduleBox);

        // 按钮栏（操作44）
        var buttonPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 18, 0, 0),
        };
        root.Children.Add(buttonPanel);

        _runNowButton = new Button
        {
            Name = "AutoExtractRunNowButton",
            Height = 44,
            MinWidth = 116,
            Margin = new Thickness(0, 0, 10, 8),
            Padding = new Thickness(16, 0, 16, 0),
        };
        var runNowText = new TextBlock();
        runNowText.SetResourceReference(TextBlock.TextProperty, "立即运行一次");
        _runNowButton.Content = runNowText;
        _runNowButton.Click += AutoExtractRunNow_Click;
        buttonPanel.Children.Add(_runNowButton);

        _logButton = new Button
        {
            Name = "AutoExtractLogButton",
            Height = 44,
            MinWidth = 96,
            Margin = new Thickness(0, 0, 10, 8),
            Padding = new Thickness(16, 0, 16, 0),
        };
        var logText = new TextBlock();
        logText.SetResourceReference(TextBlock.TextProperty, "查看日志");
        _logButton.Content = logText;
        _logButton.Click += ShowAutoExtractLog_Click;
        buttonPanel.Children.Add(_logButton);

        _refreshButton = new Button { Height = 44, Margin = new Thickness(0, 0, 10, 8) };
        _refreshButton.SetResourceReference(ContentControl.ContentProperty, "刷新任务状态");
        _refreshButton.Click += async (_, _) => await RefreshScheduleAsync();
        buttonPanel.Children.Add(_refreshButton);
        _resetButton = new Button { Height = 44, Margin = new Thickness(0, 0, 10, 8) };
        _resetButton.SetResourceReference(ContentControl.ContentProperty, "重置处理记录");
        _resetButton.Click += (_, _) =>
        {
            if (MessageBox.Show(Localization.Get("重置后将重新检查所有压缩包。源文件和已有结果会保留，同名目录不会被覆盖。"),
                Localization.Get("重置处理记录"), MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            try
            {
                AutoExtractStore.ClearProcessed();
                SetStatus(() => Localization.Get("已重置处理记录。"));
            }
            catch (Exception ex) { ShowAutoExtractError(Localization.Get("重置失败。") + " " + AutomationText.Detail(ex.Message)); }
        };
        buttonPanel.Children.Add(_resetButton);

        if (!isInline)
        {
            _closeButton = new Button
            {
                Height = 44,
                MinWidth = 96,
                Margin = new Thickness(0, 0, 10, 8),
                Padding = new Thickness(16, 0, 16, 0),
                IsCancel = true,
            };
            var closeText = new TextBlock();
            closeText.SetResourceReference(TextBlock.TextProperty, "关闭");
            _closeButton.Content = closeText;
            _closeButton.Click += (_, _) => RequestClose?.Invoke();
            buttonPanel.Children.Add(_closeButton);
        }

        // 状态文字
        _statusText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        root.Children.Add(_statusText);

        // 说明文字（防超限说明等）
        var notesPanel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        root.Children.Add(notesPanel);

        var note1 = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            FontSize = 12,
        };
        note1.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        note1.SetResourceReference(TextBlock.TextProperty, "关闭应用后，Windows 仍会按计划运行。可在任务计划程序中查看或删除任务。");
        notesPanel.Children.Add(note1);

        var note2 = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            FontSize = 12,
        };
        note2.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        _limitNote = note2;
        notesPanel.Children.Add(note2);

        var note3 = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            FontSize = 12,
        };
        note3.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        _settleNote = note3;
        notesPanel.Children.Add(note3);
        var historyNote = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0)
        };
        historyNote.SetResourceReference(TextBlock.TextProperty, "更换输出目录会重新处理。源文件和已有结果会保留。");
        historyNote.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        notesPanel.Children.Add(historyNote);

        ApplyStyles(browseSourceBtn, browseOutputBtn);
        _sourceBox.SetResourceReference(AutomationProperties.NameProperty, "监控文件夹");
        _outputBox.SetResourceReference(AutomationProperties.NameProperty, "解压到");
        _scheduleBox.SetResourceReference(AutomationProperties.NameProperty, "运行频率");
        _enableCheckBox.SetResourceReference(AutomationProperties.NameProperty, "启用智能解压");
        _runNowButton.SetResourceReference(AutomationProperties.NameProperty, "立即运行一次");
        _logButton.SetResourceReference(AutomationProperties.NameProperty, "查看日志");
        browseSourceBtn.SetResourceReference(AutomationProperties.NameProperty, "浏览监控文件夹");
        browseOutputBtn.SetResourceReference(AutomationProperties.NameProperty, "浏览输出文件夹");
        InitializeUi();
    }

    private void ApplyStyles(Button browse1, Button browse2)
    {
        if (TryFindResource("BoxDotSecondaryButton") is Style secStyle)
        {
            _runNowButton.Style = secStyle;
            _logButton.Style = secStyle;
            _refreshButton.Style = secStyle;
            _resetButton.Style = secStyle;
            browse1.Style = secStyle;
            browse2.Style = secStyle;
            if (_closeButton is not null) _closeButton.Style = secStyle;
        }
    }

    private void InitializeUi()
    {
        _suppressAutoExtract = true;
        try
        {
            _enableCheckBox.IsEnabled = false;
            _scheduleBox.IsEnabled = false;
            RefreshScheduleChoices(0);
            try
            {
                _options = AutoExtractStore.LoadOptions();
                _sourceBox.Text = _options.SourceDirectory;
                _outputBox.Text = _options.OutputDirectory;
                if (_options.IsUsable) _options.Validate();
            }
            catch (Exception ex)
            {
                _configurationError = "无法加载智能解压设置。" + ex.Message;
                SetStatus(() => AutomationText.Detail(_configurationError));
            }
            UpdateNotes();
        }
        finally { _suppressAutoExtract = false; }
    }

    private void SetStatus(Func<string> message)
    {
        _statusMessage = message;
        _statusText.Text = message();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // A relabelled frequency must never register or change a Windows task.
        var previous = _suppressAutoExtract;
        _suppressAutoExtract = true;
        try
        {
            RefreshScheduleChoices(_scheduleBox.SelectedIndex);
            UpdateNotes();
            if (_statusMessage is not null) _statusText.Text = _statusMessage();
        }
        finally { _suppressAutoExtract = previous; }
    }

    private void RefreshScheduleChoices(int selectedIndex)
    {
        _scheduleBox.Items.Clear();
        foreach (var choice in ScheduleChoices)
            _scheduleBox.Items.Add(choice.Value == AutoExtractSchedule.Daily
                ? Localization.Format(choice.Text, _dailyHour)
                : Localization.Get(choice.Text));
        _scheduleBox.SelectedIndex = selectedIndex;
    }

    private void UpdateNotes()
    {
        _limitNote.Text = Localization.T($"单包解压量超过 {AutoExtractPlanner.FormatSize(_options.MaxExpandedBytes)} 时会停止。");
        _settleNote.Text = Localization.T($"文件停止写入 {_options.SettleSeconds} 秒后才会处理，仍在写入的文件留到下一轮。");
    }

    private void UpdateButtons()
    {
        _refreshButton.IsEnabled = !_updatingSchedule;
        _resetButton.IsEnabled = _manual is null && !_updatingSchedule;
        _enableCheckBox.IsEnabled = !_updatingSchedule && _enableCheckBox.IsChecked.HasValue;
        _scheduleBox.IsEnabled = _enableCheckBox.IsEnabled;
    }

    internal static (bool? Checked, string Message) DescribeStatus(ScheduledTaskManager.Status status,
        bool configured, string? next) => status.State switch
    {
        ScheduledTaskManager.Registration.Enabled => (true,
            status.Schedule is null ? Localization.Get("任务已注册，无法显示自定义或停用的计划。")
                : next is null ? Localization.Get("已启用智能解压。") : Localization.T($"已启用智能解压，下次运行 {next}。")),
        ScheduledTaskManager.Registration.Disabled => (false, Localization.Get("Windows 中的任务已停用。")),
        ScheduledTaskManager.Registration.Missing => (false, Localization.Get(configured
            ? "智能解压已关闭。" : "请选择两个目录后启用智能解压。")),
        _ => (null, AutomationText.Detail(status.Error ?? "无法确认计划任务状态，请刷新后再试。"))
    };

    // All task queries run on a worker. Always re-read the real task, including
    // after a failed registration, deactivation or frequency change.
    private async Task RefreshScheduleAsync(Func<string?>? change = null)
    {
        if (_updatingSchedule) return;
        _updatingSchedule = true;
        UpdateButtons();
        SetStatus(() => Localization.Get("正在确认计划任务状态…"));
        try
        {
            var (status, error, next) = await Task.Run(() => _scheduleOperation(change));
            var presentation = DescribeStatus(status, _options.IsUsable, next);
            _suppressAutoExtract = true;
            _enableCheckBox.IsChecked = presentation.Checked;
            if (status.Schedule is { } schedule)
            {
                _dailyHour = schedule.Hour;
                RefreshScheduleChoices(Array.FindIndex(ScheduleChoices, choice => choice.Value == schedule.Schedule));
            }
            else if (presentation.Checked == true) _scheduleBox.SelectedIndex = -1;
            SetStatus(() => string.Join(Environment.NewLine, new[]
            {
                AutomationText.Detail(error), AutomationText.Detail(_configurationError),
                DescribeStatus(status, _options.IsUsable, next).Message,
            }.Where(t => !string.IsNullOrWhiteSpace(t))));
        }
        catch (Exception ex)
        {
            _suppressAutoExtract = true;
            _enableCheckBox.IsChecked = null;
            var error = ex.Message;
            SetStatus(() => Localization.Get("无法确认计划任务状态。") + " " + AutomationText.Detail(error));
        }
        finally
        {
            _suppressAutoExtract = false;
            _updatingSchedule = false;
            UpdateButtons();
        }
    }

    private async void AutoExtract_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressAutoExtract || _updatingSchedule) return;
        if (_enableCheckBox.IsChecked != true)
        {
            await RefreshScheduleAsync(ScheduledTaskManager.Unregister);
            return;
        }
        if (!SaveAutoExtractOptions())
        {
            _suppressAutoExtract = true;
            _enableCheckBox.IsChecked = false;
            _suppressAutoExtract = false;
            return;
        }
        var frequency = CurrentSchedule();
        var hour = _dailyHour;
        await RefreshScheduleAsync(() => ScheduledTaskManager.Register(Environment.ProcessPath, frequency, hour));
    }

    private async void AutoExtractField_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressAutoExtract) return;
        if (sender != _scheduleBox)
        {
            if (SaveAutoExtractOptions()) SetStatus(() => Localization.Get("已保存智能解压目录。"));
            return;
        }
        if (_updatingSchedule || _enableCheckBox.IsChecked != true || _scheduleBox.SelectedIndex < 0) return;
        var frequency = CurrentSchedule();
        var hour = _dailyHour;
        await RefreshScheduleAsync(() => ScheduledTaskManager.Register(Environment.ProcessPath, frequency, hour));
    }

    private void BrowseAutoExtractSource_Click(object sender, RoutedEventArgs e)
    {
        if (PickFolder("选择要监控的文件夹", _sourceBox.Text) is { } folder)
        {
            _sourceBox.Text = folder;
            if (SaveAutoExtractOptions()) SetStatus(() => Localization.Get("已保存智能解压目录。"));
        }
    }

    private void BrowseAutoExtractOutput_Click(object sender, RoutedEventArgs e)
    {
        if (PickFolder("选择解压输出文件夹", _outputBox.Text) is { } folder)
        {
            _outputBox.Text = folder;
            if (SaveAutoExtractOptions()) SetStatus(() => Localization.Get("已保存智能解压目录。"));
        }
    }

    private string? PickFolder(string title, string current)
    {
        var dialog = new OpenFolderDialog { Title = Localization.Get(title) };

        if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }

        var window = Window.GetWindow(this);
        return (window is not null ? dialog.ShowDialog(window) : dialog.ShowDialog()) == true
            && !string.IsNullOrWhiteSpace(dialog.FolderName)
            ? dialog.FolderName
            : null;
    }

    /// <summary>立即运行一次（手动触发，不等计划任务；异步防重复运行）。</summary>
    private async void AutoExtractRunNow_Click(object sender, RoutedEventArgs e)
    {
        if (_manual is not null)
        {
            _manual.Cancel();
            _runNowButton.IsEnabled = false;
            SetStatus(() => Localization.Get("正在取消。已完成的结果会保留。"));
            return;
        }
        if (!SaveAutoExtractOptions()) return;
        using var cancellation = new CancellationTokenSource();
        _manual = cancellation;
        UpdateButtons();
        var label = (TextBlock)_runNowButton.Content;
        label.SetResourceReference(TextBlock.TextProperty, "取消本次运行");
        _runNowButton.SetResourceReference(AutomationProperties.NameProperty, "取消本次运行");
        SetStatus(() => Localization.Get("正在扫描并解压…"));
        try
        {
            var summary = await AutoExtractRunner.RunAsync(_options, cancellation.Token);
            SetStatus(() => DescribeRun(summary));
            if (IsLoaded && Window.GetWindow(this) is { } parent)
                MessageBox.Show(parent, _statusText.Text, Localization.Get("智能解压"), MessageBoxButton.OK,
                    summary.HasProblems ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetStatus(() => Localization.Get("运行已取消。源文件和已完成的结果会保留。"));
        }
        catch (Exception ex)
        {
            var error = ex.Message;
            SetStatus(() => Localization.Get("运行失败。") + " " + AutomationText.Detail(error));
        }
        finally
        {
            _manual = null;
            label.SetResourceReference(TextBlock.TextProperty, "立即运行一次");
            _runNowButton.SetResourceReference(AutomationProperties.NameProperty, "立即运行一次");
            _runNowButton.IsEnabled = true;
            UpdateButtons();
        }
    }

    internal static string DescribeRun(AutoExtractSummary summary)
    {
        var lines = new List<string>
        {
            Localization.T($"已扫描 {summary.Scanned} 个压缩包，本轮待处理 {summary.Pending} 个。"),
            Localization.T($"成功 {summary.Succeeded} · 失败 {summary.ArchiveFailures} · 跳过 {summary.Skipped}"),
            Localization.T($"目录错误 {summary.DirectoryErrors} · 扫描错误 {summary.FileScanErrors} · 设置或记录错误 {summary.StateErrors}"),
        };
        if (summary.HasProblems)
        {
            if (!string.IsNullOrEmpty(summary.LastError)) lines.Add(AutomationText.Detail(summary.LastError));
            lines.Add(Localization.Get("请查看日志了解详情。"));
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>打开日志文件（无人值守场景下唯一的排错依据）。</summary>
    private void ShowAutoExtractLog_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(AutoExtractStore.LogPath))
        {
            var parent = Window.GetWindow(this);
            var msg = Localization.Get("首次运行后才会生成日志。");
            if (parent is not null)
            {
                MessageBox.Show(parent, msg, Localization.Get("智能解压日志"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(msg, Localization.Get("智能解压日志"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return;
        }

        try
        {
            AutomationStateFile.Validate(AutoExtractStore.LogPath);
            Process.Start(new ProcessStartInfo(AutoExtractStore.LogPath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            var parent = Window.GetWindow(this);
            var msg = Localization.Get("无法打开日志。") + " " + AutomationText.Detail(ex.Message)
                + Environment.NewLine + AutoExtractStore.LogPath;
            if (parent is not null)
            {
                MessageBox.Show(parent, msg, Localization.Get("智能解压日志"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(msg, Localization.Get("智能解压日志"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    /// <summary>把界面上的值写入配置文件。目录没填全时提示并返回 false。</summary>
    private bool SaveAutoExtractOptions()
    {
        var source = _sourceBox?.Text?.Trim() ?? string.Empty;
        var output = _outputBox?.Text?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(output))
        {
            SetStatus(() => Localization.Get("请填写监控目录和输出目录。"));
            return false;
        }

        try
        {
            _options = AutoExtractStore.UpdateDirectories(source, output);
            _configurationError = null;
            UpdateNotes();
        }
        catch (Exception ex)
        {
            _configurationError = "无法保存智能解压设置。" + ex.Message;
            SetStatus(() => AutomationText.Detail(_configurationError));
            return false;
        }

        return true;
    }

    private AutoExtractSchedule CurrentSchedule()
        => _scheduleBox?.SelectedIndex is >= 0 and < 4
            ? ScheduleChoices[_scheduleBox.SelectedIndex].Value
            : AutoExtractSchedule.Hourly;

    private void ShowAutoExtractError(string message)
    {
        var parent = Window.GetWindow(this);
        if (parent is not null)
        {
            MessageBox.Show(parent, message, Localization.Get("智能解压"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            MessageBox.Show(message, Localization.Get("智能解压"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
