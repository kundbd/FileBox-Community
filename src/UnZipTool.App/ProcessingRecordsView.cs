using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using UnZipTool.App.ViewModels;

namespace UnZipTool.App;

/// <summary>
/// 「处理记录」可复用视图：
/// 清简主题下作为主窗口内独立内容页（isInline = true）；
/// 其他主题下由 ProcessingRecordsWindow 包装（isInline = false）。
/// </summary>
internal sealed class ProcessingRecordsView : UserControl
{
    private readonly MainViewModel _model;
    private readonly bool _isInline;
    private readonly DataGrid _grid;
    private readonly ListCollectionView _recordsView;
    private readonly TextBox _detail;
    private readonly Button _open;
    private readonly Button _retry;
    private readonly Button _exportCsv;
    private readonly Button? _close;
    private readonly TextBlock _heading;
    private readonly TextBlock _logLevelText;
    private readonly TextBlock _summary;
    private readonly WrapPanel _filterPanel;
    private readonly ComboBox _operationFilterBox;
    private readonly ComboBox _statusFilterBox;
    private ProcessingRecord? _selected;
    private bool _isSubscribed;

    internal Action? RequestHide { get; set; }
    internal Action? RequestClose { get; set; }

    internal TextBlock LogLevelText => _logLevelText;
    internal ComboBox OperationFilterBox => _operationFilterBox;
    internal ComboBox StatusFilterBox => _statusFilterBox;
    internal Button ExportCsvButton => _exportCsv;

    internal ProcessingRecordsView(MainViewModel model, bool isInline = true)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _isInline = isInline;
        DataContext = model;

        if (isInline)
        {
            SetResourceReference(BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        }
        else
        {
            Margin = new Thickness(18);
        }

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = layout;

        // 顶部区域：标题 + 日志级别 + 状态汇总 + 筛选栏
        var headerPanel = new StackPanel();
        Grid.SetRow(headerPanel, 0);
        layout.Children.Add(headerPanel);

        _heading = new TextBlock
        {
            FontSize = isInline ? 40 : 18,
            FontWeight = isInline ? FontWeights.Light : FontWeights.SemiBold,
        };
        if (isInline)
        {
            _heading.LineHeight = 46;
        }
        _heading.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        if (isInline) _heading.SetResourceReference(TextBlock.TextProperty, "处理记录");
        else _heading.SetBinding(TextBlock.TextProperty, new Binding(nameof(MainViewModel.ProcessingTitle)));
        headerPanel.Children.Add(_heading);

        _logLevelText = new TextBlock
        {
            FontSize = isInline ? 14 : 12,
            Margin = new Thickness(0, 4, 0, 4),
        };
        _logLevelText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        AutomationProperties.SetName(_logLevelText, "日志级别");
        headerPanel.Children.Add(_logLevelText);

        _summary = new TextBlock
        {
            FontSize = isInline ? 16 : 12,
            Margin = new Thickness(0, 0, 0, isInline ? 12 : 8),
            TextWrapping = TextWrapping.Wrap,
        };
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _summary.SetBinding(TextBlock.TextProperty, new Binding(nameof(MainViewModel.ProcessingSummary)));
        headerPanel.Children.Add(_summary);

        _filterPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 10),
            VerticalAlignment = VerticalAlignment.Center,
        };
        headerPanel.Children.Add(_filterPanel);

        var opLabel = new TextBlock
        {
            Text = "操作类型：",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 6),
            FontSize = 13,
        };
        opLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _filterPanel.Children.Add(opLabel);

        _operationFilterBox = new ComboBox
        {
            Height = 40,
            MinWidth = 110,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 6),
            ItemsSource = new[] { "全部", "解压", "压缩", "文档转换", "图片转换" },
            SelectedIndex = 0,
        };
        AutomationProperties.SetName(_operationFilterBox, "操作类型");
        _filterPanel.Children.Add(_operationFilterBox);

        var statusLabel = new TextBlock
        {
            Text = "结果状态：",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 6),
            FontSize = 13,
        };
        statusLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _filterPanel.Children.Add(statusLabel);

        _statusFilterBox = new ComboBox
        {
            Height = 40,
            MinWidth = 110,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 6),
            ItemsSource = new[] { "全部", "成功", "失败", "跳过", "取消", "处理中", "等待" },
            SelectedIndex = 0,
        };
        AutomationProperties.SetName(_statusFilterBox, "结果状态");
        _filterPanel.Children.Add(_statusFilterBox);

        // 中间区域：处理记录列表（DataGrid）
        _grid = new DataGrid
        {
            IsReadOnly = true,
            AutoGenerateColumns = false,
            ItemsSource = model.ProcessingRecords,
            SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserResizeRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            RowHeight = 44,
            FontSize = 14,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            BorderThickness = new Thickness(0),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_grid, ScrollBarVisibility.Disabled);
        _grid.SetResourceReference(Control.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        _grid.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "DividerStrokeColorDefaultBrush");

        AddColumn("操作", nameof(ProcessingRecord.OperationText), new DataGridLength(84), withTooltip: false);
        AddColumn("来源", nameof(ProcessingRecord.Name), new DataGridLength(1, DataGridLengthUnitType.Star), withTooltip: true, tooltipPath: nameof(ProcessingRecord.Source));
        AddColumn("状态", nameof(ProcessingRecord.StateText), new DataGridLength(72), withTooltip: false);
        AddColumn("结果位置", nameof(ProcessingRecord.Destination), new DataGridLength(1.4, DataGridLengthUnitType.Star), withTooltip: true);
        AddColumn("时间", nameof(ProcessingRecord.TimeText), new DataGridLength(72), withTooltip: false);

        _recordsView = new ListCollectionView(model.ProcessingRecords);
        _recordsView.Filter = obj => obj is ProcessingRecord r && PassesFilter(r);
        _recordsView.LiveFilteringProperties.Add(nameof(ProcessingRecord.State));
        _recordsView.IsLiveFiltering = true;
        _grid.ItemsSource = _recordsView;

        Grid.SetRow(_grid, 1);
        layout.Children.Add(_grid);

        // 底部区域：说明 + 详情文本框 + 动作按钮
        var bottomPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        Grid.SetRow(bottomPanel, 2);
        layout.Children.Add(bottomPanel);

        var note = new TextBlock
        {
            Text = "记录仅在本次运行保留，不保存密码。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        bottomPanel.Children.Add(note);

        _detail = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            Height = 72,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
        };
        _detail.SetResourceReference(Control.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        _detail.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        _detail.SetResourceReference(Control.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        bottomPanel.Children.Add(_detail);

        var buttonsPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 10, 0, 0),
        };
        bottomPanel.Children.Add(buttonsPanel);

        _retry = new Button
        {
            Content = "仅重试失败",
            Command = model.RetryProcessingCommand,
            ToolTip = "只重新执行失败的记录；成功 / 跳过 / 取消项不动。仍会经过密码与输出冲突确认。",
            Padding = isInline ? new Thickness(16, 0, 16, 0) : new Thickness(14, 8, 14, 8),
            Height = 44,
            Margin = new Thickness(0, 0, 10, 8),
        };
        buttonsPanel.Children.Add(_retry);

        _open = new Button
        {
            Content = "打开结果位置",
            IsEnabled = false,
            ToolTip = "只有成功且路径确实存在的记录可用。",
            Padding = isInline ? new Thickness(16, 0, 16, 0) : new Thickness(14, 8, 14, 8),
            Height = 44,
            Margin = new Thickness(0, 0, 10, 8),
        };
        _open.Click += OpenSelectedResult;
        buttonsPanel.Children.Add(_open);

        _exportCsv = new Button
        {
            Content = "导出 CSV",
            ToolTip = "导出当前记录为 CSV 表格",
            Padding = isInline ? new Thickness(16, 0, 16, 0) : new Thickness(14, 8, 14, 8),
            Height = 44,
            Margin = new Thickness(0, 0, 10, 8),
        };
        AutomationProperties.SetName(_exportCsv, "导出 CSV");
        buttonsPanel.Children.Add(_exportCsv);

        var workflowBtn = new Button
        {
            Content = "自动化工作流",
            ToolTip = "打开自动化工作流独立页面",
            Padding = isInline ? new Thickness(16, 0, 16, 0) : new Thickness(14, 8, 14, 8),
            Height = 44,
            Margin = new Thickness(0, 0, 10, 8),
        };
        AutomationProperties.SetName(workflowBtn, "自动化工作流");
        workflowBtn.Click += (_, _) =>
        {
            RequestHide?.Invoke();
            RequestClose?.Invoke();
            if (Application.Current.MainWindow is MainWindow mw) mw.ShowWorkflowPage();
        };
        buttonsPanel.Children.Add(workflowBtn);

        var schedulerBtn = new Button
        {
            Content = "任务调度",
            ToolTip = "打开跨模式多任务调度独立页面",
            Padding = isInline ? new Thickness(16, 0, 16, 0) : new Thickness(14, 8, 14, 8),
            Height = 44,
            Margin = new Thickness(0, 0, 10, 8),
        };
        AutomationProperties.SetName(schedulerBtn, "任务调度");
        schedulerBtn.Click += (_, _) =>
        {
            RequestHide?.Invoke();
            RequestClose?.Invoke();
            if (Application.Current.MainWindow is MainWindow mw) mw.ShowSchedulerPage();
        };
        buttonsPanel.Children.Add(schedulerBtn);
        void SyncComposeNavigation()
        {
            var visibility=AppTheme.CurrentVisualTheme==AppVisualTheme.Editorial?Visibility.Collapsed:Visibility.Visible;
            workflowBtn.Visibility=schedulerBtn.Visibility=visibility;
        }
        SyncComposeNavigation();
        Loaded+=(_,_)=>SyncComposeNavigation();
        IsVisibleChanged+=(_,e)=>{if(e.NewValue is true)SyncComposeNavigation();};

        if (!isInline)
        {
            _close = new Button
            {
                Content = "关闭",
                Padding = new Thickness(14, 8, 14, 8),
                Height = 44,
                Margin = new Thickness(0, 0, 10, 8),
                IsCancel = true,
            };
            _close.Click += (_, _) => RequestClose?.Invoke();
            buttonsPanel.Children.Add(_close);
        }

        // Attach only after all controls exist: a non-empty collection can select
        // its current item while the DataGrid is being added to the visual tree.
        _grid.SelectionChanged += (_, _) => ShowSelected();
        _operationFilterBox.SelectionChanged += OnFilterSelectionChanged;
        _statusFilterBox.SelectionChanged += OnFilterSelectionChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;

        ApplyStyles();
        RefreshLogView();
        ShowSelected();
    }

    private void AddColumn(string header, string path, DataGridLength width, bool withTooltip, string? tooltipPath = null)
    {
        var textStyle = new Style(typeof(TextBlock));
        textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        textStyle.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        textStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(8, 0, 8, 0)));
        if (withTooltip)
        {
            textStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(tooltipPath ?? path)));
        }

        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path),
            Width = width,
            ElementStyle = textStyle,
        });
    }

    private void ApplyStyles()
    {
        if (TryFindResource("GridRowStyle") is Style rowStyle) _grid.RowStyle = rowStyle;
        if (TryFindResource("GridCellStyle") is Style cellStyle) _grid.CellStyle = cellStyle;
        if (TryFindResource("GridHeaderStyle") is Style headerStyle) _grid.ColumnHeaderStyle = headerStyle;

        if (_isInline)
        {
            var plainRows = new Style(typeof(DataGridRow), _grid.RowStyle);
            foreach (var property in new[] { DataGridRow.IsSelectedProperty, UIElement.IsMouseOverProperty })
            {
                var trigger = new Trigger { Property = property, Value = true };
                trigger.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("ApplicationPageBackgroundThemeBrush")));
                if (property == DataGridRow.IsSelectedProperty)
                {
                    trigger.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("TextFillColorPrimaryBrush")));
                    trigger.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
                }
                plainRows.Triggers.Add(trigger);
            }
            _grid.RowStyle = plainRows;
            if (TryFindResource("BoxDotSecondaryButton") is Style btnStyle)
            {
                _retry.Style = btnStyle;
                _open.Style = btnStyle;
                _exportCsv.Style = btnStyle;
            }
        }
    }

    private bool PassesFilter(ProcessingRecord record)
    {

        var selectedOp = _operationFilterBox.SelectedItem as string;
        if (!string.IsNullOrWhiteSpace(selectedOp) && selectedOp != "全部" && selectedOp != "全部操作")
        {
            if (!string.Equals(record.OperationText, selectedOp, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        var selectedStatus = _statusFilterBox.SelectedItem as string;
        if (!string.IsNullOrWhiteSpace(selectedStatus) && selectedStatus != "全部" && selectedStatus != "全部状态")
        {
            if (!string.Equals(record.StateText, selectedStatus, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private IEnumerable<ProcessingRecord> GetEffectiveRecords()
    {

        return _model.ProcessingRecords.Where(PassesFilter);
    }

    private void OnFilterSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _recordsView.Refresh();
        UpdateSummary();
        ShowSelected();
    }

    private void UpdateSummary()
    {
        BindingOperations.ClearBinding(_summary, TextBlock.TextProperty);
        _summary.Text = ProcessingLogService.Summary(GetEffectiveRecords());
    }

    private void RefreshLogView()
    {
        _logLevelText.Text = Localization.Get("处理记录");
        _detail.Height = 128;
        _filterPanel.Visibility = Visibility.Visible;
        _exportCsv.Visibility = Visibility.Visible;

        _recordsView.Refresh();

        UpdateSummary();
    }

    private async void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出处理记录",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            FileName = $"处理记录_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
            DefaultExt = ".csv",
        };

        var owner = Window.GetWindow(this);
        var result = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (result != true)
        {
            return;
        }

        var filePath = dialog.FileName;

        var report = ProcessingLogService.BuildCsv(GetEffectiveRecords());

        try
        {
            var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
            await File.WriteAllTextAsync(filePath, report, utf8Bom);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"写入文件失败：{ex.Message}",
                "导出错误",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyStyles();
        Subscribe();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unsubscribe();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue)
        {
            Subscribe();
        }
        else
        {
            Unsubscribe();
        }
    }

    internal void Subscribe()
    {
        if (_model is null) return;

        if (!_isSubscribed)
        {
            _model.ProcessingRecords.CollectionChanged += OnRecordsChanged;
            ((System.Collections.Specialized.INotifyCollectionChanged)_recordsView).CollectionChanged += OnFilteredRecordsChanged;
            _model.PropertyChanged += OnModelPropertyChanged;
            _isSubscribed = true;
        }

        RefreshLogView();
        ShowSelected();
    }

    internal void Unsubscribe()
    {
        if (_model is null) return;

        if (_isSubscribed)
        {
            _model.ProcessingRecords.CollectionChanged -= OnRecordsChanged;
            ((System.Collections.Specialized.INotifyCollectionChanged)_recordsView).CollectionChanged -= OnFilteredRecordsChanged;
            _model.PropertyChanged -= OnModelPropertyChanged;
            _isSubscribed = false;
        }

        if (_selected is not null)
        {
            _selected.PropertyChanged -= OnSelectedChanged;
            _selected = null;
        }
    }

    internal void Detach()
    {
        Unsubscribe();
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsBusy))
        {
            ShowSelected();
        }
        else if (e.PropertyName == nameof(MainViewModel.ProcessingSummary))
        {
            UpdateSummary();
        }
    }

    private void OnRecordsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        UpdateSummary();
        ShowSelected();
    }

    private void OnFilteredRecordsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => UpdateSummary();

    private void OnSelectedChanged(object? sender, PropertyChangedEventArgs e) => ShowSelected();

    private void ShowSelected()
    {
        var next = _grid.SelectedItem as ProcessingRecord;
        if (!ReferenceEquals(next, _selected))
        {
            if (_selected is not null)
            {
                _selected.PropertyChanged -= OnSelectedChanged;
            }

            _selected = next;

            if (_selected is not null && _isSubscribed)
            {
                _selected.PropertyChanged += OnSelectedChanged;
            }
        }

        if (_selected is null)
        {
            _detail.Text = _model.ProcessingRecords.Count == 0
                ? "本次还没有处理记录。开始一次解压 / 压缩 / 转换后会出现在这里。"
                : "选择一项查看完整原因和结果路径。";
        }
        else
        {
            _detail.Text = ProcessingLogService.Details(_selected);
        }

        _open.IsEnabled = !_model.IsBusy && _selected?.HasResult == true;
    }

    private void OpenSelectedResult(object sender, RoutedEventArgs e)
    {
        if (_model.IsBusy || _selected is not { HasResult: true } record)
        {
            return;
        }

        try
        {
            var target = Directory.Exists(record.Destination)
                ? record.Destination
                : Path.GetDirectoryName(record.Destination);

            if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target))
            {
                return;
            }

            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception)
        {
            _detail.Text = "暂时无法打开该位置，请检查文件是否被移动。";
        }
    }
}
