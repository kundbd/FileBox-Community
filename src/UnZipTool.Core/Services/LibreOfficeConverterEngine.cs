using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>调用本机 LibreOffice，以独立的临时配置与输出目录隔离用户会话。</summary>
public sealed class LibreOfficeConverterEngine : IConverterEngine
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan OutputTimeout = TimeSpan.FromMinutes(5);

    /// <summary>每次重新查询本机安装位置，支持运行期间安装、移动或卸载。</summary>
    public string? ExecutablePath => Locate();

    /// <summary>用户手动选择的本地 soffice.exe 路径，适用于便携版。</summary>
    public static string? ConfiguredPath { get; set; }
    private static string? FromEnvironment => Environment.GetEnvironmentVariable("FILEBOX_SOFFICE");

    public ConverterEngine Kind => ConverterEngine.LibreOffice;
    public bool IsAvailable => ExecutablePath is not null;
    public string UnavailableReason =>
        "未检测到 LibreOffice。可指定本机的 soffice.exe，或前往 https://www.libreoffice.org/download/ 安装。";

    public async Task ConvertAsync(ConvertOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        var source = Path.GetFullPath(options.SourcePath);
        var destination = Path.GetFullPath(options.DestinationPath);
        var target = DocumentTargets.FromExtension(Path.GetExtension(destination));
        if (!DocumentKinds.CanConvert(Kind, source) || !target.HasValue
            || !DocumentTargets.CanConvert(Kind, DocumentKinds.Detect(source), target.Value))
            throw new ArchiveServiceException("LibreOffice 不支持此转换组合。");

        if (!File.Exists(source)) throw new ArchiveServiceException($"找不到源文件：{Path.GetFileName(source)}");
        var executable = ExecutablePath ?? throw new ArchiveServiceException(UnavailableReason);
        var extension = DocumentTargets.Extension(target.Value);
        var fileName = Path.GetFileNameWithoutExtension(source) + extension;

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(OutputTimeout);
            using var output = new ConversionOutput(destination, fileName, options.ApprovedOutputs, timeout.Token);
            await RunLibreOfficeAsync(executable, source, output, extension[1..], timeout.Token).ConfigureAwait(false);
            output.Publish(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ArchiveServiceException("LibreOffice 转换超时。请检查源文件，或尝试分批处理。");
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new ArchiveServiceException($"LibreOffice 转换失败：{ex.Message}", ex);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task RunLibreOfficeAsync(
        string executable, string source, ConversionOutput output, string target, CancellationToken token)
    {
        // Windows 的 .com 入口适用于命令行转换，会等待实际转换进程结束。
        var console = Path.ChangeExtension(executable, ".com");
        var useConsole = File.Exists(console);
        var profile = Path.Combine(Path.GetTempPath(), "FileBox.Community", "office-" + Guid.NewGuid().ToString("N"));
        ArchivePathGuard.ValidateRoot(profile);
        try
        {
            token.ThrowIfCancellationRequested();
            var user = Directory.CreateDirectory(Path.Combine(profile, "user"));
            var temporary = Directory.CreateDirectory(Path.Combine(profile, "temp"));
            var extensions = Directory.CreateDirectory(Path.Combine(profile, "extensions"));
            File.WriteAllText(Path.Combine(user.FullName, "registrymodifications.xcu"), PrivateProfile);

            var info = new ProcessStartInfo
            {
                FileName = useConsole ? console : executable,
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList =
                {
                    "-env:UserInstallation=" + new Uri(profile).AbsoluteUri,
                    // 批量格式转换无需初始化词典、求解器等捆绑扩展。
                    "-env:BUNDLED_EXTENSIONS=" + new Uri(extensions.FullName).AbsoluteUri,
                    "--headless", "--norestore", "--nologo", "--nodefault",
                    "--convert-to", target, "--outdir", output.DirectoryPath, source,
                },
            };
            info.Environment["SAL_DISABLESKIA"] = "1";
            info.Environment["SAL_DISABLE_OPENCL"] = "1";
            info.Environment["TEMP"] = temporary.FullName;
            info.Environment["TMP"] = temporary.FullName;

            using var process = Process.Start(info) ?? throw new ArchiveServiceException("无法启动 LibreOffice。");
            try
            {
                await process.WaitForExitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 仅结束本次创建、使用隔离配置的进程树，不枚举或终止其他 LibreOffice 会话。
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or TimeoutException)
                {
                    // 取消后不发布任何结果。进程未释放的文件留在临时目录。
                }
                throw;
            }

            if (process.ExitCode != 0)
                throw new ArchiveServiceException($"LibreOffice 转换失败，退出码为 {process.ExitCode}。");

            // 旧版只有 .exe 时，启动器可能在子进程写入文件之前就退出。
            if (!useConsole)
            {
                long previous = 0;
                for (var i = 0; i < 40; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var file = new FileInfo(output.FilePath);
                    if (file.Exists && file.Length > 0 && previous == file.Length) return;
                    previous = file.Exists ? file.Length : 0;
                    await Task.Delay(250, token).ConfigureAwait(false);
                }
                throw new ArchiveServiceException("LibreOffice 未生成完整文件。请检查文档或使用新版 LibreOffice。");
            }
        }
        finally
        {
            ConversionOutput.RemoveTemporaryDirectory(profile);
        }
    }

    // 只写入本次无头实例的临时配置，不修改用户的 LibreOffice 选项。
    private const string PrivateProfile = """
        <?xml version="1.0" encoding="UTF-8"?>
        <oor:items xmlns:oor="http://openoffice.org/2001/registry" xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <item oor:path="/org.openoffice.Office.Common/Security/Scripting">
            <prop oor:name="DisableMacrosExecution" oor:op="fuse"><value>true</value></prop>
            <prop oor:name="BlockUntrustedRefererLinks" oor:op="fuse"><value>true</value></prop>
          </item>
          <item oor:path="/org.openoffice.Office.Common/Misc">
            <prop oor:name="UseOpenCL" oor:op="fuse"><value>false</value></prop>
          </item>
          <item oor:path="/org.openoffice.Office.Common/VCL">
            <prop oor:name="UseSkia" oor:op="fuse"><value>false</value></prop>
          </item>
          <item oor:path="/org.openoffice.Office.Writer/Content/Update">
            <prop oor:name="Link" oor:op="fuse"><value>2</value></prop>
          </item>
          <item oor:path="/org.openoffice.Office.Calc/Content/Update">
            <prop oor:name="Link" oor:op="fuse"><value>2</value></prop>
          </item>
          <item oor:path="/org.openoffice.Office.Jobs/Jobs/org.openoffice.Office.Jobs:Job['UpdateCheck']/Arguments">
            <prop oor:name="AutoCheckEnabled" oor:op="fuse" oor:type="xs:boolean"><value>false</value></prop>
          </item>
        </oor:items>
        """;

    // 只读取本机安装位置和用户指定的便携版路径，不执行当前目录或 PATH 中碰巧同名的程序。
    private static string? Locate()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var configured = ValidLocalExecutable(ConfiguredPath) ?? ValidLocalExecutable(FromEnvironment);
        if (configured is not null) return configured;

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var uno = machine.OpenSubKey(@"SOFTWARE\LibreOffice\UNO");
                using var location = uno?.OpenSubKey("InstallPath");
                if ((location?.GetValue(null) ?? uno?.GetValue("InstallPath")) is string installPath
                    && ValidLocalExecutable(Path.Combine(installPath, "soffice.exe")) is { } registered)
                    return registered;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException
                                           or UnauthorizedAccessException or IOException)
            {
                // 注册表读取受限时继续检查本机标准安装目录。
            }
        }

        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        };
        foreach (var folder in folders)
        foreach (var name in new[] { "LibreOffice", "LibreOffice 7" })
        {
            if (ValidLocalExecutable(Path.Combine(folder, name, "program", "soffice.exe")) is { } candidate)
                return candidate;
        }
        return null;
    }

    internal static string? ValidLocalExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return null;

        try
        {
            var file = Path.GetFullPath(path);
            var name = Path.GetFileName(file);
            if (!name.Equals("soffice.exe", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("soffice.com", StringComparison.OrdinalIgnoreCase))
                return null;
            if (new DriveInfo(Path.GetPathRoot(file)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
                return null;
            return File.Exists(file) && File.Exists(Path.ChangeExtension(file, ".bin")) ? file : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
