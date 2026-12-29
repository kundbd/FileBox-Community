using System.IO;
using CommunityToolkit.Mvvm.Input;
using UnZipTool.Core.Services;
using UnZipTool.Core.IO;

namespace UnZipTool.App.ViewModels;

public partial class MainViewModel
{
    public event Action<bool, string>? ArchiveRecoveryCompleted;
    private string _browserDirectory = "";
    private string? _browserArchive;
    private OutputApproval? _openedZip;
    private IReadOnlyList<string> _browserDirectories = [""];
    public IReadOnlyList<string> BrowserDirectories => _browserDirectories;
    public string BrowserDirectory
    {
        get => _browserDirectory;
        set
        {
            value ??= ""; if (_browserDirectory == value) return;
            _browserDirectory = value; OnPropertyChanged(); OnPropertyChanged(nameof(BrowserLocation));
            EntriesView.Refresh(); OnPropertyChanged(nameof(VisibleEntryCount)); OnPropertyChanged(nameof(EntriesSummary));
            BrowserUpCommand.NotifyCanExecuteChanged();
        }
    }
    public string BrowserLocation => BrowserDirectory.Length == 0 ? Localization.Get("全部文件") : BrowserDirectory;
    public bool CanEditZip => !IsBusy && !IsBatchMode && ArchiveFilePath is { Length: > 0 } path
        && _openedZip?.Contains(path) == true;
    public bool CanRecoverZip => !IsBusy && !IsBatchMode && ArchiveFilePath?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true;
    private void NotifyWorkbenchState(bool rebuild = false)
    {
        OnPropertyChanged(nameof(CanEditZip)); OnPropertyChanged(nameof(CanRecoverZip));
        if (!rebuild) return;
        var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { "" };
        foreach (var entry in Entries)
        {
            var name = entry.FileName.Replace('\\', '/'); var index = name.IndexOf('/');
            while (index >= 0) { folders.Add(name[..(index + 1)]); index = name.IndexOf('/', index + 1); }
        }
        _browserDirectories = folders.ToArray(); OnPropertyChanged(nameof(BrowserDirectories));
        if (_browserArchive != ArchiveFilePath || !folders.Contains(BrowserDirectory)) BrowserDirectory = "";
        _browserArchive = ArchiveFilePath;
    }
    private bool CanBrowserUp() => BrowserDirectory.Length > 0;
    [RelayCommand(CanExecute = nameof(CanBrowserUp))]
    private void BrowserUp()
    {
        var trimmed = BrowserDirectory.TrimEnd('/'); var separator = trimmed.LastIndexOf('/');
        BrowserDirectory = separator < 0 ? "" : trimmed[..(separator + 1)];
    }
    public async Task<ArchivePreview?> ReadSafePreviewAsync(string entry)
    {
        if (IsBusy || string.IsNullOrEmpty(ArchiveFilePath)) return null;
        ArchivePreview? preview = null; using var busy = EnterBusy(); _cts = new CancellationTokenSource();
        try
        {
            await RunWithPasswordAsync(ArchiveFilePath, async password =>
                preview = await SafeArchivePreview.ReadAsync(ArchiveFilePath, entry, password, _cts.Token));
            StatusText = preview is null ? "已取消预览。" : "软件内预览，不会运行包内程序。";
            return preview;
        }
        catch (OperationCanceledException) { StatusText = "已取消预览。"; return null; }
        catch (Exception e) { StatusText = "无法预览：" + e.Message; return null; }
        finally { _cts.Dispose(); _cts = null; }
    }
    public async Task EditZipAsync(ZipEditRequest request)
    {
        if (!CanEditZip) return;
        var path = ArchiveFilePath!;
        bool success = false; string message;
        IsBusy = true; _cts = new CancellationTokenSource(); ProgressValue = 0;
        try
        {
            var edit = request with { SourceVersion = _openedZip };
            success = await RunWithPasswordAsync(path, password => new ZipEditService().EditAsync(path, edit, password,
                new Progress<double>(p => { ProgressValue = p; ProgressText = $"{p:F0}%"; }), _cts.Token));
            message = success ? "ZIP 已更新；未重新设置或保存密码。" : "已取消编辑，原包未修改。";
        }
        catch (OperationCanceledException) { message = "已取消编辑，原包未修改。"; }
        catch (Exception e) { message = "编辑失败，原包未修改：" + e.Message; }
        finally { _cts.Dispose(); _cts = null; IsBusy = false; }
        if (success) await LoadFileAsync(path);
        StatusText = message;
    }
    public async Task RecoverZipAsync(string destination)
    {
        if (!CanRecoverZip) return;
        var path = ArchiveFilePath!;
        IsBusy = true; _cts = new CancellationTokenSource(); ProgressValue = 0;
        try
        {
            await RunWithPasswordAsync(path, async password =>
            {
                var result = await new ZipRecoveryService().RecoverAsync(path, destination, password,
                    new Progress<double>(p => { ProgressValue = p; ProgressText = $"{p:F0}%"; }), _cts.Token);
                StatusText = result.Describe(); ArchiveRecoveryCompleted?.Invoke(result.Issues.Count == 0, StatusText + "\n\n" + destination);
            });
        }
        catch (OperationCanceledException) { StatusText = "已取消恢复，原包未修改。"; }
        catch (Exception e) { StatusText = "恢复失败，原包未修改：" + e.Message; ArchiveRecoveryCompleted?.Invoke(false, StatusText); }
        finally { _cts.Dispose(); _cts = null; IsBusy = false; }
    }
}
