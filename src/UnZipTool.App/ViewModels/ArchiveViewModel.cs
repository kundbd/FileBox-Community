using System.Collections.ObjectModel;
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

/// <summary>
/// 压缩包视图模型：负责打开压缩包、条目列表展示与解压流程控制。
///
/// 属性：ArchivePath / Entries / Progress / IsExtracting / StatusText
/// 命令：OpenCommand / ExtractCommand / CancelCommand（均为 AsyncRelayCommand 或 RelayCommand）
///
/// 使用方式（以 MainWindow 为例）：
/// <code>
/// DataContext = new ArchiveViewModel(new ArchiveService());
/// // XAML 绑定：{Binding ArchivePath} {Binding Entries} {Binding Progress}
/// //            {Binding IsExtracting} {Binding StatusText}
/// // 命令绑定：{Binding OpenCommand} {Binding ExtractCommand} {Binding CancelCommand}
/// </code>
/// </summary>
public partial class ArchiveViewModel : ObservableObject
{
    private readonly IArchiveService _archiveService;
    private CancellationTokenSource? _cts;

    /// <summary>当前打开的压缩包路径。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExtractCommand))]
    private string? _archivePath;

    /// <summary>是否正在解压：控制 UI 状态（按钮可用性、Busy 遮罩等）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExtractCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isExtracting;

    /// <summary>解压进度（0-100，按已解压文件数量计算）。</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>状态提示文字。</summary>
    [ObservableProperty]
    private string _statusText = "拖拽或选择一个压缩包开始（zip / rar / 7z / tar.gz / tar.bz2 / tar.xz）";

    /// <summary>压缩包内文件条目列表，供 DataGrid / ListView 绑定。</summary>
    public ObservableCollection<ArchiveEntry> Entries { get; } = [];

    /// <summary>构造函数（可注入服务实现，便于单元测试时 mock）。</summary>
    public ArchiveViewModel(IArchiveService? archiveService = null)
        => _archiveService = archiveService ?? new ArchiveService();

    // ─────────────────────────────────────────────────────────────
    // CanExecute 守卫
    // ─────────────────────────────────────────────────────────────

    private bool CanOpen()
        => !IsExtracting && !string.IsNullOrWhiteSpace(ArchivePath);

    private bool CanExtract()
        => !IsExtracting && !string.IsNullOrWhiteSpace(ArchivePath);

    private bool CanCancel()
        => IsExtracting;

    // ─────────────────────────────────────────────────────────────
    // 命令（[RelayCommand] 源生成器自动生成 ICommand 属性）
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// “打开”：打开 ArchivePath 指定的压缩包并加载条目列表。
    /// 生成的是 AsyncRelayCommand（IAsyncRelayCommand），await 期间自动禁用按钮。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private Task OpenAsync()
        => LoadArchiveAsync(ArchivePath!);

    /// <summary>
    /// “解压到指定目录”：解压到 <paramref name="targetDirectory"/>；
    /// 不传参数时使用默认目录（压缩包同目录下的 “文件名_解压后”）。
    /// <code>
    /// &lt;Button Command="{Binding ExtractCommand}" /&gt;                          &lt;!-- 默认目录 --&gt;
    /// &lt;Button Command="{Binding ExtractCommand}" CommandParameter="D:\Out" /&gt;  &lt;!-- 指定目录 --&gt;
    /// </code>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExtract))]
    private async Task ExtractAsync(string? targetDirectory = null)
    {
        var archivePath = ArchivePath!;
        var outputDirectory = string.IsNullOrWhiteSpace(targetDirectory)
            ? BuildOutputDirectory(archivePath)
            : targetDirectory;

        try
        {
            Directory.CreateDirectory(outputDirectory);
        }
        catch (Exception ex)
        {
            StatusText = $"无法创建输出目录：{ex.Message}";
            return;
        }

        IsExtracting = true;
        Progress = 0;
        _cts = new CancellationTokenSource();

        // Progress<double> 的回调经 Dispatcher 封送回 UI 线程后更新进度
        var dispatcher = Application.Current.Dispatcher;
        var progress = new Progress<double>(percent => dispatcher.BeginInvoke(() =>
        {
            Progress = percent;
            StatusText = $"正在解压（{percent:F0}%）…";
        }));

        try
        {
            await _archiveService.ExtractToDirectoryAsync(
                archivePath, outputDirectory, progress, _cts.Token);

            Progress = 100;
            StatusText = $"解压完成！输出目录：{outputDirectory}";
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消解压。";
        }
        catch (ArchiveServiceException ex)
        {
            // 业务异常：文件不存在 / 格式不支持 / 损坏 / 加密 → 友好提示
            StatusText = $"解压失败：{ex.Message}";
        }
        catch (Exception ex)
        {
            // 兜底：非预期异常不让程序崩溃
            StatusText = $"解压失败：{ex.Message}";
        }
        finally
        {
            IsExtracting = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>“取消”：触发 CancellationTokenSource.Cancel() 中止解压。</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    // ─────────────────────────────────────────────────────────────
    // 公共方法（供拖放 / 文件对话框等视图行为调用）
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 打开压缩包：自动检测格式 → OpenArchive 读取条目 → 填充 Entries 列表。
    /// </summary>
    public async Task LoadArchiveAsync(string path)
    {
        if (IsExtracting || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        // ① 自动检测格式
        if (!_archiveService.IsSupportedFile(path))
        {
            StatusText = $"不支持的格式：{Path.GetFileName(path)}（支持 zip / rar / 7z / tar / tar.gz / tar.bz2 / tar.xz）";
            return;
        }

        ArchivePath = path;
        Progress = 0;

        try
        {
            // 枚举条目涉及完整 IO 扫描，放后台线程避免卡 UI
            var entries = await Task.Run(() => _archiveService.OpenArchive(path));

            // ② 加载条目：Core 模型 → UI 模型
            Entries.Clear();
            foreach (var info in entries)
            {
                Entries.Add(ToUiEntry(info));
            }

            var totalSize = entries.Sum(static e => e.Size);
            StatusText = $"已就绪：{Path.GetFileName(path)}（共 {entries.Count} 个文件，合计 {FormatSize(totalSize)}）";
        }
        catch (ArchiveServiceException ex)
        {
            // 打开失败（不存在 / 不支持 / 损坏 / 加密）→ 友好错误提示
            Entries.Clear();
            StatusText = $"打开失败：{ex.Message}";
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 私有辅助
    // ─────────────────────────────────────────────────────────────

    private static ArchiveEntry ToUiEntry(ArchiveEntryInfo info)
        => new(
            Name: info.FileName,
            Size: info.Size,
            CompressedSize: info.CompressedSize,
            LastModifiedTime: info.ModifiedTime);

    private static string BuildOutputDirectory(string archivePath)
        => Path.Combine(
            Path.GetDirectoryName(archivePath)
                ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            ArchiveInput.GetArchiveBaseName(archivePath) + "_解压后");

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F1} KB",
        _ => $"{bytes} B"
    };
}
