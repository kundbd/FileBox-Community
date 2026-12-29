using System.IO;
using System.Windows;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Automation;
using UnZipTool.Core.IO;
using UnZipTool.Core.Services;

namespace UnZipTool.App;

/// <summary>命令行请求的动作。</summary>
internal enum CommandAction
{
    /// <summary>没有命令行参数，正常启动界面。</summary>
    LaunchGui,

    /// <summary>无界面解压（右键菜单「用 FileBox CE 解压」）。</summary>
    Extract,

    /// <summary>启动界面并载入指定压缩包（右键菜单「用 FileBox CE 打开」）。</summary>
    OpenWithGui,

    /// <summary>启动界面并进入压缩模式，预填一个文件 / 文件夹（右键菜单「用 FileBox CE 压缩」）。</summary>
    CompressWithGui,

    /// <summary>执行一次自动解压（由计划任务调用）。</summary>
    AutoExtract,

    /// <summary>注册右键菜单（在安装期间按用户选择调用）。</summary>
    RegisterShell,

    /// <summary>移除右键菜单（仅移除当前程序的菜单）。</summary>
    UnregisterShell,
}

/// <summary>解析结果。</summary>
/// <param name="Action">要执行的动作。</param>
/// <param name="Path">关联的文件路径；<see cref="CommandAction.LaunchGui"/> 时为 <see langword="null"/>。</param>
internal readonly record struct CommandRequest(CommandAction Action, string? Path)
{
    public bool NoOpen { get; init; }
    public bool Quiet { get; init; }
}

/// <summary>
/// 资源管理器菜单和“打开方式”使用以下命令。
/// <code>
/// FileBox.exe --extract "C:\下载\资料.zip"   解到 资料_解压后，完成后打开该目录，退出
/// FileBox.exe --open    "C:\下载\资料.zip"   打开界面并载入该压缩包
/// FileBox.exe --compress "C:\下载\资料"      打开界面并进入压缩模式，只预填该来源
/// </code>
///
/// <c>--extract</c> 遇到加密包时会**只弹密码框**（不打开主窗口）；加 <c>--quiet</c>
/// 则不弹任何窗口、也不索取密码，直接以非零退出码收场（供计划任务 / 脚本使用）。
///
/// 仅传入一个绝对路径时，只载入界面。菜单命令用 <c>"%1"</c> 传递含空格的路径。
/// </summary>
internal static class HeadlessCommands
{
    /// <summary>无界面解压开关。</summary>
    public const string ExtractSwitch = "--extract";

    /// <summary>打开界面并载入压缩包。</summary>
    public const string OpenSwitch = "--open";

    /// <summary>
    /// 打开界面并进入压缩模式，预填一个文件 / 文件夹。
    ///
    /// **只预填，绝不自动压缩** —— 格式与输出位置必须由用户在界面上确认。
    /// </summary>
    public const string CompressSwitch = "--compress";

    /// <summary>执行一次自动解压（无参数开关，由计划任务调用）。</summary>
    public const string AutoExtractSwitch = "--auto-extract";

    /// <summary>注册右键菜单（安装包调用；用**当前 exe 的路径**注册）。</summary>
    public const string RegisterShellSwitch = "--register-shell";

    /// <summary>移除右键菜单（卸载流程调用）。</summary>
    public const string UnregisterShellSwitch = "--unregister-shell";

    /// <summary>
    /// 解析命令行。
    ///
    /// 无法识别或缺少路径时返回 <see cref="CommandAction.LaunchGui"/> ——
    /// 宁可正常开界面，也不要因为参数写错而静默什么都不做。
    /// </summary>
    public static CommandRequest Parse(string[] args)
    {
        if (args is null || args.Length == 0)
        {
            return new CommandRequest(CommandAction.LaunchGui, null);
        }

        // 自动解压是独立开关，不带值，先单独判断
        if (args.Length == 1 && string.Equals(args[0], AutoExtractSwitch, StringComparison.OrdinalIgnoreCase))
        {
            return new CommandRequest(CommandAction.AutoExtract, null);
        }

        // 安装包用的开关，同样不带值。
        // 大小写不敏感：安装包的 CustomAction 里命令是手写的，写错大小写不该静默失效。
        if (args.Length == 1 && string.Equals(args[0], RegisterShellSwitch, StringComparison.OrdinalIgnoreCase))
        {
            return new CommandRequest(CommandAction.RegisterShell, null);
        }

        if (args.Length == 1 && string.Equals(args[0], UnregisterShellSwitch, StringComparison.OrdinalIgnoreCase))
        {
            return new CommandRequest(CommandAction.UnregisterShell, null);
        }

        // The value immediately after a path switch is data. Even a file named
        // "--register-shell" must never cause a registry change.
        var actions = 0;
        for (int index = 0; index < args.Length; index++)
        {
            switch (args[index].ToLowerInvariant())
            {
                case "--extract" or "--compress" or "--open":
                    actions++;
                    index++;
                    break;
                case "--auto-extract" or "--register-shell" or "--unregister-shell" or "--cleanup-integration" or "--archive":
                    actions++;
                    break;
            }
        }
        if (actions > 1) return new CommandRequest(CommandAction.LaunchGui, null);

        for (var i = 0; i < args.Length; i++)
        {
            var isExtract = string.Equals(args[i], ExtractSwitch, StringComparison.OrdinalIgnoreCase);
            var isOpen = string.Equals(args[i], OpenSwitch, StringComparison.OrdinalIgnoreCase);
            var isCompress = string.Equals(args[i], CompressSwitch, StringComparison.OrdinalIgnoreCase);

            if (!isExtract && !isOpen && !isCompress)
            {
                continue;
            }

            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])
                || args[i + 1].ToLowerInvariant() is "--quiet" or "--no-open")
            {
                // 开关后面没有路径
                return new CommandRequest(CommandAction.LaunchGui, null);
            }

            // Preserve the positional filename, even if it resembles an action.
            // Unknown trailing values and duplicate flags are ambiguous in scripts.
            var options = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var j = 0; j < args.Length; j++)
            {
                if (j == i || j == i + 1) continue;
                if (args[j].ToLowerInvariant() is "--no-open" or "--quiet")
                {
                    if (isExtract && options.Add(args[j])) continue;
                }
                else if (j < i && args[j].StartsWith("--", StringComparison.Ordinal)
                    && !args.Contains("--quiet", StringComparer.OrdinalIgnoreCase)) continue;
                return new CommandRequest(CommandAction.LaunchGui, null);
            }

            return new CommandRequest(
                isExtract ? CommandAction.Extract
                    : isCompress ? CommandAction.CompressWithGui
                    : CommandAction.OpenWithGui,
                args[i + 1])
            {
                NoOpen = options.Contains("--no-open"),
                Quiet = options.Contains("--quiet"),
            };
        }

        // Windows 'Open with' supplies a quoted positional filename.
        if (args.Length == 1 && !args[0].StartsWith("-", StringComparison.Ordinal)
            && Path.IsPathFullyQualified(args[0]))
            return new CommandRequest(CommandAction.OpenWithGui, args[0]);
        return new CommandRequest(CommandAction.LaunchGui, null);
    }

    /// <summary>
    /// 无界面解压的退出码。
    ///
    /// 之所以把它们具名而不是散在返回语句里：密码相关分支（取消 / 无法索取）
    /// 是这次新增的约定，测试与调用方都要能按名字读出语义。
    /// </summary>
    internal static class ExtractExitCode
    {
        /// <summary>解压成功。</summary>
        public const int Success = 0;

        /// <summary>指定路径上没有文件。</summary>
        public const int FileMissing = 2;

        /// <summary>扩展名不受支持的压缩包格式。</summary>
        public const int UnsupportedFormat = 3;

        /// <summary>解压服务报错（损坏、路径穿越等业务异常）。</summary>
        public const int ServiceFailure = 5;

        /// <summary>未预料的异常。</summary>
        public const int UnexpectedFailure = 6;

        /// <summary>需要密码，但当前模式无法向用户索取（quiet）。</summary>
        public const int PasswordUnavailable = 7;

        /// <summary>用户在密码框上点了取消。</summary>
        public const int PasswordCancelled = 8;
    }

    /// <summary>
    /// 执行无界面解压。返回进程退出码（0 成功）。
    ///
    /// ## 反馈方式
    ///
    /// 无界面进程没有窗口，反馈只能靠：
    /// · **成功** → 打开目标目录（比弹窗更实用：用户下一步就是想看文件）
    /// · **失败** → 弹消息框说明原因（静默失败最让人困惑）
    ///
    /// 密码重试的**每一轮都重新过这道闸门**，重试不是放行后门。
    ///
    /// ## 加密压缩包
    ///
    /// 底层对「密码错误」和「完全没给密码」抛的是同一个异常，无法预先区分，
    /// 所以流程只能是：先试（可能没密码）→ 失败就问 → 拿到再试。
    /// 问密码这件事交给注入的 <see cref="IArchivePasswordProvider"/>：
    /// · 生产（非 quiet）未注入时用 <see cref="WpfPasswordPromptProvider"/> ——
    ///   在 <c>Program.Main</c> 的 STA 线程上弹出既有密码框，**不会打开主窗口**；
    /// · <paramref name="quiet"/> 为真（计划任务 / 脚本）时**永不弹窗、永不请求密码**，
    ///   遇到加密包直接以明确非零退出码收场。
    ///
    /// 退出码见 <see cref="ExtractExitCode"/>。
    /// </summary>
    /// <param name="archivePath">要解压的压缩包路径。</param>
    /// <param name="noOpen">成功后不要打开目标目录。</param>
    /// <param name="quiet">静默模式：不弹任何窗口，也不索取密码。</param>
    /// <param name="passwordProvider">
    /// 密码入口；<see langword="null"/> 表示生产装配（非 quiet 时自动用 WPF 密码窗）。
    /// 测试注入假实现来验证重试 / 取消 / 不询问三条分支。quiet 时本参数被忽略。
    /// </param>
    public static int RunExtract(
        string archivePath,
        bool noOpen = false,
        bool quiet = false,
        IArchivePasswordProvider? passwordProvider = null)
    {
        void ReportError(string message)
        {
            if (quiet)
                Console.Error.WriteLine(message);
            else
                ShowError(message);
        }

        // ① 基本校验
        if (!File.Exists(archivePath))
        {
            ReportError($"文件不存在：\n{archivePath}");
            return ExtractExitCode.FileMissing;
        }

        var archiveService = new ArchiveService();

        if (!archiveService.IsSupportedFile(archivePath))
        {
            ReportError(
                $"不支持的压缩包格式：{Path.GetFileName(archivePath)}\n\n"
                + "支持 zip / rar / 7z / tar 及其 gz / bz2 / xz 变体。");
            return ExtractExitCode.UnsupportedFormat;
        }

        // ② 目标目录：压缩包同目录下的「文件名_解压后」
        var outputDirectory = Path.Combine(
            Path.GetDirectoryName(archivePath) ?? Environment.CurrentDirectory,
            ArchiveInput.GetArchiveBaseName(archivePath) + "_解压后");

        // quiet 永不弹密码框：即使调用方传了入口也忽略。
        // 非 quiet 未注入时才装配真实 WPF 密码窗（构造是惰性的，不碰 WPF）。
        var passwordPrompt = quiet ? null : passwordProvider ?? new WpfPasswordPromptProvider();

        try
        {

            string? password = null;

            while (true)
            {
                try
                {
                    // ④ 打开与解压都带**同一个** password。
                    // 列目录这一步也要密码：加密头格式（如加密 7z）连条目都读不出来，
                    // 只给解压那一步会卡在列表阶段。
                    var entries = archiveService.OpenArchive(archivePath, password);

                    // ZIP can disclose encryption without reading file contents. Ask before
                    // attempting extraction, so cancelling creates no empty output files.
                    if (string.IsNullOrEmpty(password) && entries.Any(static entry => entry.IsEncrypted))
                        throw new ArchiveEncryptedException(archivePath);

                    // 解压（阻塞等待：无界面模式没有消息循环要维持响应）
                    NewDirectoryExtraction
                        .ExtractAsync(archiveService, archivePath, outputDirectory, password)
                        .GetAwaiter()
                        .GetResult();

                    // ⑤ 成功反馈：打开目标目录
                    if (!noOpen && !quiet)
                        OpenDirectory(outputDirectory);

                    return ExtractExitCode.Success;
                }
                catch (ArchiveEncryptedException)
                {
                    if (passwordPrompt is null)
                    {
                        ReportError(
                            $"这个压缩包已加密，需要密码才能解压：\n{Path.GetFileName(archivePath)}\n\n"
                            + "当前为静默模式（--quiet），不会弹出密码输入框。");
                        return ExtractExitCode.PasswordUnavailable;
                    }

                    // 上一轮是否真的用过密码 —— 决定提示措辞（见 IArchivePasswordProvider）：
                    // 第一次失败时用户根本还没输过，不能说"密码不正确"。
                    var entered = passwordPrompt.RequestPassword(
                        archivePath,
                        isRetry: !string.IsNullOrEmpty(password));

                    if (entered is null)
                    {
                        // 取消是用户的主动选择，不是"解压失败"：
                        // 这里刻意不走 ReportError，免得取消之后又弹一个错误框。
                        Console.Error.WriteLine("已取消：解压加密压缩包需要密码。");
                        return ExtractExitCode.PasswordCancelled;
                    }

                    password = entered;
                }
            }
        }
        catch (Exception ex) when (ex is ArchiveServiceException or IOException or UnauthorizedAccessException)
        {
            ReportError($"解压失败：{ex.Message}");
            return ExtractExitCode.ServiceFailure;
        }
        catch (Exception ex)
        {
            ReportError($"解压失败：{ex.Message}");
            return ExtractExitCode.UnexpectedFailure;
        }
    }

    /// <summary>
    /// 执行一次自动解压（由计划任务调用）。返回进程退出码。
    ///
    /// **刻意不弹任何消息框**：计划任务可能在用户未登录时运行，那时弹窗会一直挂着；
    /// 就算登录了，后台任务突然弹窗也很打扰。所有信息写进日志，
    /// 界面上会在下次打开时展示上次结果。
    ///
    /// 退出码约定：
    ///   0 正常（含"没有需要处理的东西"）
    ///   1 未配置
    ///   2 有失败项（让计划任务的"上次运行结果"显示为非零，便于排查）
    /// </summary>
    public static int RunAutoExtract()
    {
        try
        {
            var options = AutoExtractStore.LoadOptions();

            if (!options.IsUsable)
            {
                AutoExtractStore.Log("跳过：尚未配置监控目录或输出目录。");
                return 1;
            }

            var summary = AutoExtractRunner.Run();

            return summary.Failed > 0 ? 2 : 0;
        }
        catch (Exception ex)
        {
            // 兜底：任何未预料的异常都要落日志，否则计划任务只会显示一个非零退出码
            AutoExtractStore.Log($"异常终止：{ex}");
            return 9;
        }
    }

    /// <summary>在资源管理器中打开目录；打不开也不影响退出码。</summary>
    private static void OpenDirectory(string directory)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // 没有资源管理器可用时不报错：文件已经解出来了，这才是重点
        }
    }

    /// <summary>
    /// 安装程序与设置页共用同一份右键命令列表。静默调用失败时通过退出码报告。
    /// </summary>
    public static int RunRegisterShell()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
        {
            return 1;
        }

        try
        {
            ShellIntegration.Install(exe);
            return 0;
        }
        catch (Exception ex)
        {
            WriteInstallerDiagnostic($"注册右键菜单失败：{ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// 卸载当前程序的菜单和计划任务。任一操作失败都返回非零退出码。
    /// </summary>
    public static int RunCleanupIntegration()
    {
        int exitCode = RunUnregisterShell();
        var taskError = ScheduledTaskManager.UnregisterForExecutable(Environment.ProcessPath);
        if (taskError is null) return exitCode;
        WriteInstallerDiagnostic(taskError);
        return 1;
    }

    public static int RunUnregisterShell()
    {
        try
        {
            ShellIntegration.UninstallForExecutable(Environment.ProcessPath);
            return 0;
        }
        catch (Exception ex)
        {
            var details = ex.InnerException is AggregateException errors
                ? string.Join(Environment.NewLine, errors.InnerExceptions.Select(error => error.Message))
                : ex.Message;
            WriteInstallerDiagnostic($"移除右键菜单失败：{details}");
            return 1;
        }
    }

    /// <summary>
    /// 把诊断信息写到临时目录（没有控制台可写，也不能弹窗）。
    /// 尽力而为：写不进去就算了，退出码才是给安装程序的信号。
    /// </summary>
    private static void WriteInstallerDiagnostic(string message)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "FileBox.Community-shell-integration.log");
            File.AppendAllText(path, $"{DateTime.Now:O}  {message}{Environment.NewLine}");
        }
        catch
        {
            // 诊断日志写不了不影响主流程
        }
    }

    private static void ShowError(string message)
        => MessageBox.Show(message, "文件盒子", MessageBoxButton.OK, MessageBoxImage.Warning);
}
