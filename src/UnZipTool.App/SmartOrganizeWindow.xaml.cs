using System.Diagnostics;
using System.IO;
using System.Windows;
using UnZipTool.App.ViewModels;

namespace UnZipTool.App;

/// <summary>
/// 文件助手窗口（原「智能整理预览」）。
///
/// 只承担纯视图职责：弹确认框、显示结果、把"用户点了什么"转给 ViewModel。
/// 分类规则、安全判定、文件移动全在 Core 层，便于单元测试。
/// 分类与建议全部来自内置规则。
/// </summary>
public partial class SmartOrganizeWindow : Window
{
    private readonly SmartOrganizeViewModel _viewModel;

    public SmartOrganizeWindow(SmartOrganizeViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.FilesMoved += OnFilesMoved;
        Closing += (_, args) => { if (_viewModel.IsBusy) args.Cancel = true; };
        Closed += (_, _) => _viewModel.FilesMoved -= OnFilesMoved;

        // 「打开文件夹」只在解压根目录确实存在且不忙时可用
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SmartOrganizeViewModel.IsBusy))
            {
                UpdateOpenFolderButton();
            }
        };
        UpdateOpenFolderButton();

        // 打开就算一次预览：用户不需要先点"重新预览"才能看到计划
        Loaded += OnLoadedRefresh;
    }

    private async void OnLoadedRefresh(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedRefresh;
        await RefreshSafelyAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshSafelyAsync();

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanApply)
        {
            return;
        }

        var confirmed = MessageBox.Show(
            this,
            Localization.T($"确定要整理吗？将把 {_viewModel.Rows.Count} 个文件移动到分类文件夹。只要有任何一项不安全（例如目标已有同名文件），整份计划都不会执行。"),
            Localization.Get("文件助手"),
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel);

        if (confirmed != MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            await _viewModel.ApplyAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanUndo) return;
        if (MessageBox.Show(this, Localization.Get("将还原本次整理移动的文件。文件已改变或原位置已有文件时会停止，不会覆盖。"),
                Localization.Get("撤销本次整理"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        try { await _viewModel.UndoAsync(); }
        catch (Exception error) { ShowError(error); }
    }

    /// <summary>「打开文件夹」：只打开已存在的解压根目录，绝不创建目录。</summary>
    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var root = _viewModel.RootText;

        if (_viewModel.IsBusy || string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            MessageBox.Show(
                this,
                Localization.Get("解压目录还不存在，暂时无法打开。"),
                Localization.Get("打开文件夹"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(root) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                Localization.T($"无法打开文件夹：{ex.Message}") + "\n\n" + root,
                Localization.Get("打开文件夹"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void UpdateOpenFolderButton()
        => OpenFolderButton.IsEnabled = !_viewModel.IsBusy
            && !string.IsNullOrWhiteSpace(_viewModel.RootText)
            && Directory.Exists(_viewModel.RootText);

    /// <summary>整理真的移动了文件：明确告知，并让用户知道可以从这里看到结果。</summary>
    private void OnFilesMoved(object? sender, int count)
        => MessageBox.Show(
            this,
            Localization.T($"已把 {count} 个文件移动到分类文件夹。") + "\n"
                + Localization.Get("可点击「撤销本次整理」还原。关闭此窗口后不再保留撤销记录。"),
            Localization.Get("文件助手"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);

    private async Task RefreshSafelyAsync()
    {
        try
        {
            await _viewModel.RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void ShowError(Exception ex)
        => MessageBox.Show(
            this,
            Localization.T($"预览失败：{ex.Message}"),
            Localization.Get("文件助手"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
}
