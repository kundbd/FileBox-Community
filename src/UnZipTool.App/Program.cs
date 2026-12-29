using System.Runtime.CompilerServices;
using UnZipTool.App.Services;

namespace UnZipTool.App;

/// <summary>在创建 WPF Application 和加载主题资源之前处理无界面命令。</summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("FILEBOX_SOFTWARE_RENDERING") == "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        try { return MainCore(args); }
        catch (Exception error)
        {
            CrashDiagnostics.Write(error, "startup");
            if (args.Any(value => value.ToLowerInvariant() is "--archive" or "--quiet"
                or "--auto-extract" or "--register-shell" or "--unregister-shell" or "--cleanup-integration"))
                Console.Error.WriteLine("FileBox: " + error.Message);
            else
                System.Windows.MessageBox.Show("文件盒子启动失败。请检查安装是否完整。", "FileBox Community Edition");
            return 1;
        }
    }

    private static int MainCore(string[] args)
    {
        if (ArchiveCommands.TryRun(args, out var archiveExitCode)) return archiveExitCode;

        if (args.Length == 1 && string.Equals(args[0], "--cleanup-integration", StringComparison.OrdinalIgnoreCase))
            return HeadlessCommands.RunCleanupIntegration();
        var request = HeadlessCommands.Parse(args);
        if (request.Action == CommandAction.LaunchGui &&
            args.Any(value => value.ToLowerInvariant() is "--quiet" or "--extract" or "--archive" or "--open" or "--compress" or "--register-shell"
                or "--unregister-shell" or "--cleanup-integration" or "--auto-extract")) return 2;
        if (request.Action is CommandAction.OpenWithGui or CommandAction.CompressWithGui && request.Quiet)
            return 2;
        return request.Action switch
        {
            CommandAction.Extract => HeadlessCommands.RunExtract(request.Path!, request.NoOpen, request.Quiet),
            CommandAction.AutoExtract => HeadlessCommands.RunAutoExtract(),
            CommandAction.RegisterShell => HeadlessCommands.RunRegisterShell(),
            CommandAction.UnregisterShell => HeadlessCommands.RunUnregisterShell(),
            _ => RunGui(args, request),
        };
    }

    // 独立方法避免无界面入口 JIT 时解析 GUI 构造路径。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunGui(string[] args, CommandRequest request = default)
    {
        using var instance = new GuiInstanceCoordinator();
        if (instance is { IsOwner: false })
        {
            if (instance.ForwardAsync(request).GetAwaiter().GetResult()) return 0;
            System.Windows.MessageBox.Show("文件盒子正在启动或暂时无法响应，请稍后重试。", "文件盒子");
            return 1;
        }

        var app = new App();
        App.GuiInstance = instance;
        app.InitializeComponent();
        return app.Run();
    }
}
