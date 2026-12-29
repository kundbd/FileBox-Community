using System.Threading;
using System.Windows;

namespace UnZipTool.App;

/// <summary>
/// 无界面解压时向用户索取压缩包密码，复用主界面那个 <see cref="PasswordPromptWindow"/>。
///
/// ## 为什么不直接用 MainWindow 的实现
///
/// 界面上密码框由 <c>MainWindow.RequestPassword</c> 弹出；右键 <c>--extract</c>
/// 这条路径连主窗口都不建，自然没有 MainWindow 可用。
///
/// ## 为什么不干脆跑 <c>App.Run()</c>
///
/// 跑起来就会执行 <see cref="App.OnStartup"/>，那会创建主窗口 ——
/// 而用户要的正是"只弹密码框，别开主界面"。所以这里只做两件事：
/// ① 构造 <see cref="App"/> 并调用 <see cref="App.InitializeComponent"/> 装上 App.xaml 的资源；
/// ② 用 <see cref="App.EnsureDesignResources"/> 补齐设计令牌 / 主题 / 语言包。
/// 不调用 <c>Run()</c>；同时使用 PasswordDialogOnly 抑制构造时排队的启动回调。
/// ShowDialog 会泵送该回调，因此只省略 Run 并不能保证主窗口不出现。
///
/// ## STA
///
/// WPF 窗口只能在 STA 线程上创建。生产路径由 <c>Program.Main</c> 的
/// <c>[STAThread]</c> 保证；万一从别的线程调进来（例如单元测试），
/// 这里另起一个专用 STA 线程，避免 <see cref="Window"/> 构造直接抛异常。
/// </summary>
internal static class PasswordDialogHost
{
    /// <summary>弹出密码框；用户取消返回 <see langword="null"/>。</summary>
    public static string? Show(string archivePath, bool isRetry)
    {
        // Program.Main 带 [STAThread]，生产路径就在当前线程直接弹。
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return ShowCore(archivePath, isRetry);
        }

        string? password = null;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                password = ShowCore(archivePath, isRetry);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        {
            IsBackground = true,
            Name = "UnZipTool 密码框",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new InvalidOperationException("无法显示密码输入窗口。", failure);
        }

        return password;
    }

    /// <summary>
    /// 保证 <see cref="PasswordPromptWindow"/> 在没有主窗口时也能独立 ShowDialog。
    ///
    /// 幂等：真实 GUI 启动时资源已由 <see cref="App.OnStartup"/> 装好，
    /// 这里只补齐缺失的部分；空壳 Application（单元测试）则会补上完整资源。
    /// </summary>
    internal static void EnsureResources()
    {
        if (Application.Current is { } existing)
        {
            App.EnsureDesignResources(existing);
            return;
        }

        var app = new App
        {
            PasswordDialogOnly = true,
            // 本窗口不是"应用主窗口"，关掉它不该让进程自己退出 ——
            // 解压流程还要继续走完、返回退出码。
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };

        // 只装载资源；PasswordDialogOnly 确保 ShowDialog 的消息循环不创建主窗口。
        app.InitializeComponent();

        App.EnsureDesignResources(app);
    }

    private static string? ShowCore(string archivePath, bool isRetry)
    {
        EnsureResources();

        var dialog = new PasswordPromptWindow(archivePath, isRetry)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true,
        };

        return dialog.ShowDialog() == true ? dialog.Password : null;
    }
}

/// <summary>
/// <see cref="IArchivePasswordProvider"/> 的生产实现：把请求转给 <see cref="PasswordDialogHost"/>。
///
/// 单独建这个类而不是让 <see cref="HeadlessCommands"/> 直接弹窗：
/// 无界面路径要能在测试里注入假实现，只有生产装配才走真实 WPF 窗口。
/// </summary>
internal sealed class WpfPasswordPromptProvider : IArchivePasswordProvider
{
    /// <inheritdoc />
    public string? RequestPassword(string archivePath, bool isRetry)
        => PasswordDialogHost.Show(archivePath, isRetry);
}
