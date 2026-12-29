using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;
using UnZipTool.Core.IO;

namespace UnZipTool.App.ViewModels;

/// <summary>
/// 文件检查（单包完整性校验）。
///
/// ## 结果不再弹窗，直接落在「文件检查」卡片里
///
/// 原来的 <c>ArchiveCheckCompleted</c> 事件由主窗弹 MessageBox 展示结果，
/// 长文本 + 每次打断操作；现在检查状态与结果都是**可绑定属性**，
/// 卡片内就地显示（含失败 / 取消 / 换包重置），弹窗路径已移除。
///
/// ## 迟到结果不能覆盖新结果
///
/// 检查是异步的，用户在检查途中换了压缩包、或又发起一次检查时，
/// 旧那一轮的结论可能晚一点才回来。<see cref="_archiveCheckGeneration"/>
/// 给每一轮打序号，回写前核对序号，不一致就整条丢弃。
/// </summary>
public partial class MainViewModel
{
    /// <summary>文件检查完成的兼容事件（签名与旧版一致，供既有订阅者使用）。</summary>
    public event Action<bool, string>? ArchiveCheckCompleted;

    /// <summary>
    /// 检查轮次序号。每次发起检查 / 更换压缩包 / 取消都会 +1；
    /// 异步返回后序号对不上就说明这一轮已经过期，结果直接丢弃。
    /// </summary>
    private int _archiveCheckGeneration;

    /// <summary>
    /// 文件检查结果文本（卡片内绑定）。空串表示还没检查过 / 新包已重置。
    /// </summary>
    [ObservableProperty]
    private string _archiveCheckResultText = string.Empty;

    /// <summary>本轮检查是否失败（卡片据此用警示色，而不是错误弹窗）。</summary>
    [ObservableProperty]
    private bool _archiveCheckFailed;

    /// <summary>结果详情是否展开（卡片内"详情"按钮切换，收起时长文本省略号截断）。</summary>
    [ObservableProperty]
    private bool _archiveCheckDetailsExpanded;

    /// <summary>是否有检查结果可显示（决定卡片内结果区显隐）。</summary>
    public bool HasArchiveCheckResult => !string.IsNullOrWhiteSpace(ArchiveCheckResultText);

    /// <summary>结果区文字颜色：失败 / 未通过用警示色，通过用常规前景。</summary>
    public string ArchiveCheckResultInk => ArchiveCheckFailed ? "#C62828" : "#2E6B4F";

    /// <summary>检查进行中（卡片内提示"正在检查…"，与全局忙碌区分开）。</summary>
    public bool IsArchiveCheckBusy { get; private set; }

    /// <summary>结果文本变化时刷新派生属性（显隐 / 配色）。</summary>
    partial void OnArchiveCheckResultTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasArchiveCheckResult));
        OnPropertyChanged(nameof(ArchiveCheckResultInk));
    }

    partial void OnArchiveCheckFailedChanged(bool value)
        => OnPropertyChanged(nameof(ArchiveCheckResultInk));

    /// <summary>展开 / 收起结果详情（卡片内按钮，命令绑定）。</summary>
    [RelayCommand]
    private void ToggleArchiveCheckDetails()
    {
        if (!HasArchiveCheckResult)
        {
            return;
        }

        ArchiveCheckDetailsExpanded = !ArchiveCheckDetailsExpanded;
    }

    /// <summary>
    /// 清空检查结果（换包 / 手动清除）。
    ///
    /// 同时递增轮次：换包后旧包那轮检查的迟到结论不允许落到新包上。
    /// </summary>
    public void ResetArchiveCheckResult()
    {
        _archiveCheckGeneration++;
        IsArchiveCheckBusy = false;
        ArchiveCheckDetailsExpanded = false;
        ArchiveCheckFailed = false;
        ArchiveCheckResultText = string.Empty;
    }

    public string ArchiveVolumeSummary
    {
        get
        {
            if (string.IsNullOrEmpty(ArchiveFilePath) || !ArchiveInput.IsVolumePart(ArchiveFilePath)) return "";
            try { return $"分卷包：共 {ArchiveInput.DescribeVolumes(ArchiveFilePath).Count} 卷，已归并读取。编号连续不等于数据完整，可点“检查压缩包”进一步检查。"; }
            catch (Exception e) { return "分卷未就绪：" + e.Message; }
        }
    }

    /// <summary>换了压缩包就把上一包的检查结论作废（新包不能挂着旧结果）。</summary>
    partial void OnArchiveFilePathChanged(string? value) => ResetArchiveCheckResult();

    private bool CanCheckArchive() => !IsBusy && !string.IsNullOrWhiteSpace(ArchiveFilePath);

    [RelayCommand(CanExecute = nameof(CanCheckArchive))]
    private async Task CheckArchiveAsync()
    {
        if (!CanCheckArchive()) return;
        var path = ArchiveFilePath!;

        // 新一轮：序号先加，旧一轮无论何时返回都会被判定为过期
        var generation = ++_archiveCheckGeneration;
        string? password = null;
        var requested = false;

        IsBusy = true;
        IsArchiveCheckBusy = true;
        var cts = new CancellationTokenSource();
        _cts = cts;
        ProgressValue = 0;
        ProgressText = "0%";
        StatusText = "正在检查压缩包，不会解压或修改文件…";
        ArchiveCheckDetailsExpanded = false;
        ArchiveCheckFailed = false;
        ArchiveCheckResultText = "正在检查压缩包…";

        try
        {
            for (;;)
            {
                try
                {
                    var result = await new ArchiveCheckService().CheckAsync(path, password,
                        new Progress<double>(p => { ProgressValue = p; ProgressText = $"{p:F0}%"; }), cts.Token);

                    if (generation != _archiveCheckGeneration) return;
                    StatusText = result.Describe();
                    ArchiveCheckFailed = false;
                    ArchiveCheckResultText = StatusText;
                    ArchiveCheckCompleted?.Invoke(true, StatusText);
                    break;
                }
                catch (ArchiveEncryptedException) when (!requested)
                {
                    requested = true;
                    password = PasswordProvider?.RequestPassword(path, false);
                    if (string.IsNullOrEmpty(password)) throw new OperationCanceledException();
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (generation != _archiveCheckGeneration) return;
            StatusText = "已取消压缩包检查。";
            ArchiveCheckFailed = false;
            ArchiveCheckResultText = StatusText;
        }
        catch (Exception e)
        {
            if (generation != _archiveCheckGeneration) return;
            StatusText = "检查未通过：" + e.Message + "。加密包请确认密码；分卷包请确认全部卷已放在同一目录。";
            ArchiveCheckFailed = true;
            ArchiveCheckResultText = StatusText;
            ArchiveCheckCompleted?.Invoke(false, StatusText);
        }
        finally
        {
            password = null;
            cts.Dispose();

            // 只有仍是本轮时才收尾：过期轮次不能把新包的忙碌 / 状态改掉，
            // 也不能把新包那轮刚建的 CancellationTokenSource 当成自己的释放掉。
            if (ReferenceEquals(_cts, cts))
            {
                IsArchiveCheckBusy = false;
                _cts = null;
                IsBusy = false;
            }
        }
    }
}
