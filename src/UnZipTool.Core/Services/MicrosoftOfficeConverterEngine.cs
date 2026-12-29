using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 使用本机 Word、Excel 或 PowerPoint 的 COM 接口，编译不要求安装 Office。
/// 仅关闭本次打开的文档，不按进程名结束任何 Office 进程。
/// </summary>
public sealed class MicrosoftOfficeConverterEngine : IConverterEngine
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan ConversionTimeout = TimeSpan.FromMinutes(5);

    public ConverterEngine Kind => ConverterEngine.MicrosoftOffice;
    public bool IsAvailable => IsInstalled(DocumentKind.Text)
                               || IsInstalled(DocumentKind.Spreadsheet)
                               || IsInstalled(DocumentKind.Presentation);

    public bool SupportsSource(string sourcePath)
        => DocumentKinds.CanConvert(Kind, sourcePath) && IsInstalled(DocumentKinds.Detect(sourcePath));

    public string UnavailableReason =>
        "未检测到相应的 Microsoft Office 桌面应用。也可以安装 LibreOffice 进行文档转换。";

    public async Task ConvertAsync(ConvertOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        var source = Path.GetFullPath(options.SourcePath);
        var destination = Path.GetFullPath(options.DestinationPath);
        var kind = DocumentKinds.Detect(source);
        var target = DocumentTargets.FromExtension(Path.GetExtension(destination));
        if (!DocumentKinds.CanConvert(Kind, source) || !target.HasValue
            || !DocumentTargets.CanConvert(Kind, kind, target.Value))
            throw new ArchiveServiceException("Microsoft Office 不支持此转换组合。");

        if (!File.Exists(source)) throw new ArchiveServiceException($"找不到源文件：{Path.GetFileName(source)}");
        if (!OperatingSystem.IsWindows() || !IsInstalled(kind))
            throw new ArchiveServiceException(UnavailableReason);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConversionTimeout);
        var token = timeout.Token;
        try
        {
            await Gate.WaitAsync(token).ConfigureAwait(false);
            var completion = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                // COM 调用可能等待对话框。取消后界面可立即返回，工作线程退出前仍独占转换权限。
                var thread = new Thread(() =>
                {
                    Exception? error = null;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                        using var output = new ConversionOutput(destination, null, options.ApprovedOutputs, token);
                        ConvertOnStaThread(kind, source, output.FilePath, target.Value, token);
                        output.Publish(token);
                    }
                    catch (Exception ex) { error = ex; }
                    finally
                    {
                        Gate.Release();
                        completion.SetResult(error);
                    }
                }) { IsBackground = true, Name = "FileBox Office" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
            catch
            {
                Gate.Release();
                throw;
            }

            if (await completion.Task.WaitAsync(token).ConfigureAwait(false) is { } error)
                ExceptionDispatchInfo.Capture(error).Throw();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ArchiveServiceException("Office 转换超时。请检查是否有待处理的提示，确认后重试。");
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or MissingMemberException
                                       or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new ArchiveServiceException($"Office 转换失败：{ex.GetBaseException().Message}", ex);
        }
    }

    private static (string ProgId, string Process, string Collection) Details(DocumentKind kind) => kind switch
    {
        DocumentKind.Text => ("Word.Application", "WINWORD", "Documents"),
        DocumentKind.Spreadsheet => ("Excel.Application", "EXCEL", "Workbooks"),
        DocumentKind.Presentation => ("PowerPoint.Application", "POWERPNT", "Presentations"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static bool IsInstalled(DocumentKind kind)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return Type.GetTypeFromProgID(Details(kind).ProgId) is not null; }
        catch (Exception ex) when (ex is COMException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ConvertOnStaThread(
        DocumentKind kind, string source, string destination, DocumentTargetFormat target, CancellationToken token)
    {
        var (progId, processName, collectionName) = Details(kind);
        var busy = $"{progId.Split('.')[0]} 已在使用。请先保存并关闭该应用后重试。";
        var processes = Process.GetProcessesByName(processName);
        try
        {
            if (processes.Length != 0) throw new ArchiveServiceException(busy);
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }

        var type = Type.GetTypeFromProgID(progId)
            ?? throw new ArchiveServiceException($"无法找到 {progId}。");
        var application = Activator.CreateInstance(type)
            ?? throw new ArchiveServiceException($"无法启动 {progId}。");

        object? documents = null, document = null, security = null, alerts = null;
        var ownsSession = false;
        try
        {
            documents = GetProperty(application, collectionName)
                ?? throw new ArchiveServiceException("无法访问 Office 文档集合。");
            if (!IsEmptyAndHidden(application, documents)) throw new ArchiveServiceException(busy);
            ownsSession = true;
            security = GetProperty(application, "AutomationSecurity")
                ?? throw new ArchiveServiceException("无法确认 Office 的宏安全设置，已停止转换。");
            alerts = GetProperty(application, "DisplayAlerts");
            token.ThrowIfCancellationRequested();
            if (alerts is not null)
            {
                object silent = kind switch
                {
                    DocumentKind.Text => 0,
                    DocumentKind.Spreadsheet => false,
                    _ => 1,
                };
                SetProperty(application, "DisplayAlerts", silent);
            }

            // msoAutomationSecurityForceDisable。无法设置时停止，不回退到允许宏的默认模式。
            SetProperty(application, "AutomationSecurity", 3);
            if (GetProperty(application, "AutomationSecurity") is not 3)
                throw new ArchiveServiceException("无法禁用 Office 自动化宏，已停止转换。");
            document = OpenReadOnly(documents, kind, source);
            token.ThrowIfCancellationRequested();
            SaveDocument(document, kind, destination, target);
        }
        finally
        {
            if (document is not null)
            {
                if (kind == DocumentKind.Presentation) TryInvoke(document, "Close");
                else TryInvoke(document, "Close", false);
                Release(document);
            }
            if (security is not null) RestoreProperty(application, "AutomationSecurity", security);
            if (alerts is not null) RestoreProperty(application, "DisplayAlerts", alerts);

            // 用户可能在转换过程中打开别的文档。不能退出已经显示或含有其他文档的会话。
            if (ownsSession && documents is not null && IsEmptyAndHidden(application, documents))
                TryInvoke(application, "Quit");
            if (documents is not null) Release(documents);
            Release(application);
        }
    }

    private static object OpenReadOnly(object documents, DocumentKind kind, string source)
        => (kind switch
        {
            // Word 第二项是 ConfirmConversions，第三项才是 ReadOnly。第四项关闭最近文件记录。
            DocumentKind.Text => Invoke(documents, "Open", source, false, true, false),
            // Excel 第二项是 UpdateLinks。0 表示不更新外部链接。
            DocumentKind.Spreadsheet => Invoke(documents, "Open", source, 0, true),
            DocumentKind.Presentation => Invoke(documents, "Open", source, -1, 0, 0),
            _ => null,
        }) ?? throw new ArchiveServiceException($"无法打开文档：{Path.GetFileName(source)}");

    private static void SaveDocument(object document, DocumentKind kind, string destination, DocumentTargetFormat target)
    {
        var code = OfficeSaveFormats.Resolve(kind, target)
            ?? throw new ArchiveServiceException("当前应用没有相应的导出格式。");
        if (!OfficeSaveFormats.UseFixedFormatExport(kind, target))
            Invoke(document, "SaveAs", destination, code);
        else if (kind == DocumentKind.Spreadsheet)
            Invoke(document, "ExportAsFixedFormat", code, destination);
        else
            Invoke(document, "ExportAsFixedFormat", destination, code);
    }

    private static bool IsEmptyAndHidden(object application, object documents)
        => GetProperty(documents, "Count") is 0 && GetProperty(application, "Visible") is false or 0;

    private static bool IsComFailure(Exception ex)
        => ex is TargetInvocationException or MissingMemberException or COMException or InvalidComObjectException;

    private static object? GetProperty(object target, string name)
    {
        try { return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null); }
        catch (Exception ex) when (IsComFailure(ex)) { return null; }
    }

    private static void SetProperty(object target, string name, object value)
        => target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, [value]);

    private static void RestoreProperty(object target, string name, object value)
    {
        try { SetProperty(target, name, value); }
        catch (Exception ex) when (IsComFailure(ex)) { }
    }

    private static object? Invoke(object target, string name, params object?[] args)
        => target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args);

    private static void TryInvoke(object target, string name, params object?[] args)
    {
        try { Invoke(target, name, args); }
        catch (Exception ex) when (IsComFailure(ex)) { }
    }

    [SupportedOSPlatform("windows")]
    private static void Release(object comObject)
    {
        try
        {
            if (Marshal.IsComObject(comObject)) Marshal.ReleaseComObject(comObject);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidComObjectException) { }
    }
}
