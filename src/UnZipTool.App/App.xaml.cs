using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using ModernWpf;
using UnZipTool.App.Background;
using UnZipTool.App.Services;

namespace UnZipTool.App;

/// <summary>
/// 应用启动引导：装配主题、品牌色与设计令牌。
/// </summary>
public partial class App : Application
{
    internal static GuiInstanceCoordinator? GuiInstance { get; set; }
    private System.Windows.Threading.DispatcherTimer? _externalOpenTimer;
    private bool _handlingExternalOpen;
    internal static string? StartupArchivePath { get; private set; }

    /// <summary>
    /// 生产可用的启动参数：<c>--compress &lt;文件或文件夹&gt;</c>。
    ///
    /// 右键菜单的「用 文件盒子 压缩」会传它。窗口加载完成后切到压缩模式并预填这一个来源；
    /// **只是预填，不会自动开始压缩** —— 格式与输出位置由用户确认后再点「开始」。
    /// </summary>
    internal static string? StartupCompressPath { get; private set; }

    /// <summary>
    /// 启动时装配视觉体系：
    /// ① 固定浅色主题（产品定位为白底工具类界面，不跟随系统深色）；
    /// ② 品牌强调色——ModernWpf 据此重算整套 Accent* 画刷；
    /// ③ 合并 Themes/DesignTokens.xaml（颜色 / 圆角 / 间距 / 共用样式）；
    /// ④ 用冻结画刷覆盖语义键，压住 ModernWpf 主题字典的合并顺序问题。
    ///
    /// 关于 ④：Application.Resources.MergedDictionaries 中后合并的字典会覆盖
    /// 先合并的同名键，而 <c>ui:ThemeResources</c> 会把主题字典插到列表末尾，
    /// 因此仅靠 DesignTokens.xaml 无法保证颜色生效。改为在启动时把最终色值
    /// 以冻结画刷（可跨线程共享、无变更通知开销）提交到 Application.Resources
    /// 顶层——顶层查找优先于一切合并字典，结果稳定可预期。
    /// </summary>
    internal bool PasswordDialogOnly { get; init; }
    internal static bool SuppressUserStateWrites { get; set; }

    /// <summary>后台生命周期总控（托盘和悬浮窗）。只有正常 GUI 启动路径才有。</summary>
    internal static AppLifetimeController? Lifetime { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        // ShowDialog also pumps the startup callback queued by Application's constructor.
        // A shell password prompt must not create the main window through that callback.
        if (PasswordDialogOnly) return;
        base.OnStartup(e);
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        { if (eventArgs.ExceptionObject is Exception error) CrashDiagnostics.Write(error, "process"); };
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        { CrashDiagnostics.Write(eventArgs.Exception, "background-task"); eventArgs.SetObserved(); };
        var request = HeadlessCommands.Parse(e.Args);

        if (request.Action == CommandAction.OpenWithGui)
        {
            // 记下来，等主窗口加载完成后再载入（那时 ViewModel 才就绪）
            StartupArchivePath = request.Path;
        }
        else if (request.Action == CommandAction.CompressWithGui)
        {
            // 同上：等窗口 Loaded 后切压缩模式并预填这一个来源
            StartupCompressPath = request.Path;
        }

        // 启动期异常落盘：XAML 资源解析失败会被 WPF 吞成一句「已停止工作」，
        // 没有日志就无从排查
        DispatcherUnhandledException += (_, args) =>
        {
            CrashDiagnostics.Write(args.Exception, "dispatcher");
        };

        EnsureDesignResources(this);
        var mainWindow = new MainWindow();
        mainWindow.Show();
        StartBackgroundServices(mainWindow);
        StartExternalRequestRouting(mainWindow);
        Exit += (_, _) =>
        {
            if (AutomationCoordinator.IsInitialized) AutomationCoordinator.Instance.Dispose();
            Lifetime?.Dispose();
        };
    }

    internal void StartExternalRequestRouting(MainWindow mainWindow)
    {
        if (GuiInstance is not null)
        {
            _externalOpenTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
                { Interval = TimeSpan.FromMilliseconds(250) };
            _externalOpenTimer.Tick += async (_, _) =>
            {
                if (_handlingExternalOpen || !mainWindow.CanAcceptExternalRequest || !GuiInstance.TryPeek(out _)) return;
                _handlingExternalOpen = true;
                try
                {
                    if (GuiInstance.TryTake(out var pending))
                    {
                        Lifetime?.RestoreMainWindow();
                        await mainWindow.HandleExternalRequestAsync(pending);
                    }
                }
                catch (Exception error) { CrashDiagnostics.Write(error, "external-open"); }
                finally { _handlingExternalOpen = false; }
            };
            _externalOpenTimer.Start();
            Exit += (_, _) => _externalOpenTimer.Stop();
        }
    }

    internal void StopExternalRequestRouting() => _externalOpenTimer?.Stop();

    /// <summary>
    /// 装配并启动后台组件。任何一步失败都只记一笔日志，**绝不影响主界面可用**。
    /// </summary>
    private static void StartBackgroundServices(MainWindow mainWindow)
    {
        try
        {
            var settings = new FileAppSettingsStore();

            var lifetime = new AppLifetimeController(
                mainWindow,
                settings,
                () => new Win32TrayIcon(mainWindow, Localization.Get("文件盒子")),
                new CloseChoicePrompt(),
                warn: null,
                openHelp: () => mainWindow.ShowHelpPage(),
                shutdown: () => Current.Shutdown());
            Lifetime = lifetime;
            lifetime.AttachFloatingWidget(new FloatingWidgetController(mainWindow.Dispatcher, settings,
                async (tool, paths) =>
                {
                    lifetime.RestoreMainWindow();
                    await mainWindow.RunFloatingToolAsync(tool, paths);
                }, lifetime.ExitApplication));
            lifetime.Start();
        }
        catch (Exception ex)
        {
            CrashDiagnostics.Write(ex, "background-startup");
        }
    }

    internal static void EnsureDesignResources(Application app)
    {
        ThemeText.Install();
        ArgumentNullException.ThrowIfNull(app);

        var merged = app.Resources.MergedDictionaries;

        // App.xaml 里已声明 ThemeResources / XamlControlsResources；
        // 无界面路径临时建的 Application 没有，这里补上（缺了按钮 / 输入框样式会解析失败）。
        if (!merged.OfType<ModernWpf.ThemeResources>().Any())
        {
            merged.Add(new ModernWpf.ThemeResources());
        }

        if (!merged.OfType<ModernWpf.Controls.XamlControlsResources>().Any())
        {
            merged.Add(new ModernWpf.Controls.XamlControlsResources());
        }

        // 已经装过设计令牌就不再重复；语言包也随之一并跳过。
        // 按 Source 判断而不是按某个资源键 —— 后者万一和 ModernWpf 的主题键重名，
        // 就会误判成"已装过"，把整套自定义令牌漏掉。
        if (merged.OfType<ResourceDictionary>().Any(static d =>
                d.Source?.OriginalString.Contains("DesignTokens.xaml", StringComparison.OrdinalIgnoreCase) == true))
        {
            return;
        }

        // 程序集限定（;component）：无界面路径与单元测试宿主里入口程序集都不是
        // UnZipTool，只写 /Themes/DesignTokens.xaml 会去宿主程序集里找而失败。
        var assembly = typeof(App).Assembly.GetName().Name ?? "FileBox";
        var tokens = new ResourceDictionary
        {
            Source = new Uri(
                $"pack://application:,,,/{assembly};component/Themes/DesignTokens.xaml",
                UriKind.Absolute)
        };
        merged.Add(tokens);

        var settings = AppSettings.Load();
        AppTheme.CurrentAccent = Enum.IsDefined(settings.Accent) ? settings.Accent : AppAccent.Coral;
        AppTheme.CurrentVisualTheme = Enum.IsDefined(settings.VisualTheme) ? settings.VisualTheme : AppVisualTheme.Minimal;
        AppTheme.Apply(Enum.IsDefined(settings.Theme) ? settings.Theme : AppThemeMode.Light, tokens, app.Resources);
        Localization.Apply(settings.Language, app.Resources);
    }

    /// <summary>
    /// 应用主题（启动时与用户在设置页切换时都会调用）。
    ///
    /// 之所以能"立即生效"：所有语义画刷在 XAML 里都写成 DynamicResource ——
    /// StaticResource 在加载时就固定了引用，运行期换掉字典里的画刷它不会重查。
    /// </summary>
    public static void ApplyTheme(AppThemeMode mode, ResourceDictionary? tokens = null)
    {
        var target = tokens ?? Current?.Resources.MergedDictionaries
            .OfType<ResourceDictionary>()
            .FirstOrDefault(static d => d.Contains("AccentSolidBrush"));

        if (target is null || Current is null)
        {
            return;
        }
        AppTheme.Apply(mode, target, Current.Resources);
    }

    public static void ApplyAccent(AppAccent accent)
    {
        AppTheme.CurrentAccent = Enum.IsDefined(accent) ? accent : AppAccent.Coral;
        ApplyTheme(AppTheme.CurrentMode);
    }

    public static void ApplyVisualTheme(AppVisualTheme theme)
    {
        AppTheme.CurrentVisualTheme = Enum.IsDefined(theme) ? theme : AppVisualTheme.Minimal;
        var entry = ThemeCatalog.For(AppTheme.CurrentVisualTheme);
        AppTheme.CurrentAccent = entry.DefaultAccent;
        ApplyTheme(entry.PreviewIsDark ? AppThemeMode.Dark : AppThemeMode.Light);
    }
}
