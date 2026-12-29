using System.ComponentModel;
using System.Windows;

namespace UnZipTool.App.Background;

/// <summary>
/// 「关闭询问」对话框（三选 + 记住）。抽成接口是为了让自检能注入脚本化的假实现，
/// 从而在无人值守下跑完"取消 / 保留后台 / 退出"三条分支。
/// </summary>
internal interface ICloseChoicePrompt
{
    /// <summary>弹询问并返回用户的选择。</summary>
    CloseChoiceResult Prompt(Window owner);
}

/// <summary>
/// 主窗口的**生命周期总控**：关闭询问、保留后台、恢复窗口、彻底退出，
/// 以及后台组件（托盘图标和悬浮窗）的启动与销毁。
///
/// ## 为什么需要它
///
/// 2.6 起"关闭窗口"有三种语义（询问 / 保留后台 / 直接退出），而托盘图标、
/// 通知任务、窗口状态之间又有先后依赖。把这些散落在 <c>App</c>、<c>MainWindow</c>
/// 和托盘回调里，很容易出现"退出了但通知任务还在跑""图标没了但窗口还藏着"
/// 这类只有用户才会碰到的坏状态。集中到一个类里，顺序就只有一处。
///
/// ## 三条硬规则
///
/// ① **托盘图标建不出来，就绝不隐藏主窗口** —— 否则进程变成一个用户既看不到、
///    也点不开的幽灵。此时如实提示，窗口保持打开。
/// ② **彻底退出绕过关闭询问** —— 用户已经在托盘菜单里点了「退出」，
///    再弹一次"要保留后台吗"是自相矛盾；同时取消通知任务、销毁图标。
/// ③ **Windows 注销 / 关机（SessionEnding）不弹询问** —— 系统正在结束会话，
///    弹窗只会拖住关机，而且用户也来不及点。
///
/// ## 启动时机
///
/// <see cref="Start"/> 只在**正常主窗口已经 <c>Show()</c> 之后**调用
/// （见 App.OnStartup）。右键 <c>--extract</c> 的独立密码窗、以及自检入口
/// 都不会走这条路径，因此不会在那些场景里挂后台组件。
/// </summary>
internal sealed class AppLifetimeController : IDisposable
{
    private readonly Window _window;
    private readonly IAppSettingsStore _settings;
    private readonly Func<ITrayIconHost> _trayFactory;
    private readonly ICloseChoicePrompt _prompt;
    private readonly Action<Window, string> _warn;
    private readonly Action _openHelp;
    private readonly Action _shutdown;

    private ITrayIconHost? _tray;
    private IFloatingWidgetController? _floating;

    private bool _started;
    private bool _exiting;
    private bool _sessionEnding;
    private bool _shutdownInvoked;
    private bool _disposed;
    private WindowState _restoreState = WindowState.Normal;

    /// <summary>创建总控（构造期不做任何有副作用的动作，全部在 <see cref="Start"/> 里）。</summary>
    /// <param name="window">主窗口。</param>
    /// <param name="settings">设置存储（关闭行为、通知开关）。</param>
    /// <param name="trayFactory">托盘图标工厂（在窗口 Show 之后调用）。</param>
    /// <param name="prompt">关闭询问。</param>
    /// <param name="warn">无法保留后台时的提示出口（默认弹 MessageBox）。</param>
    /// <param name="openHelp">打开帮助中心。</param>
    /// <param name="shutdown">彻底退出（生产实现是 <c>Application.Shutdown()</c>）。</param>
    public AppLifetimeController(
        Window window,
        IAppSettingsStore settings,
        Func<ITrayIconHost> trayFactory,
        ICloseChoicePrompt prompt,
        Action<Window, string>? warn,
        Action openHelp,
        Action shutdown)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _trayFactory = trayFactory ?? throw new ArgumentNullException(nameof(trayFactory));
        _prompt = prompt ?? throw new ArgumentNullException(nameof(prompt));
        _warn = warn ?? DefaultWarn;
        _openHelp = openHelp ?? throw new ArgumentNullException(nameof(openHelp));
        _shutdown = shutdown ?? throw new ArgumentNullException(nameof(shutdown));
    }

    /// <summary>当前托盘图标（还没建出来时为 null）。</summary>
    public ITrayIconHost? Tray => _tray;

    /// <summary>主窗口是否已收进后台（对界面与自检可见）。</summary>
    public bool IsHiddenToBackground { get; private set; }

    /// <summary>是否正在彻底退出。</summary>
    public bool IsExiting => _exiting;

    /// <summary>是否已经启动过后台组件。</summary>
    public bool IsStarted => _started;

    internal void AttachFloatingWidget(IFloatingWidgetController floating) => _floating = floating;

    /// <summary>
    /// 启动后台组件：订阅窗口关闭事件、系统注销事件，建托盘图标。
    ///
    /// **必须在真正的主窗口构建并 <c>Show()</c> 之后调用。**
    /// </summary>
    public void Start()
    {
        if (_disposed || _started)
        {
            return;
        }

        _started = true;

        _window.Closing += OnClosing;
        _window.Closed += OnClosed;

        if (Application.Current is { } app)
        {
            app.SessionEnding += OnSessionEnding;
        }

        EnsureTray();
        _floating?.Start();

    }

    // ───────────────────────── 关闭 / 退出 ─────────────────────────

    private bool BlockUnsafeExit()
    {
        if (_sessionEnding || (_window.DataContext is not ViewModels.MainViewModel { IsBusy: true }
            && !AutoExtractRunner.IsRunning
            && !(AutomationCoordinator.IsInitialized && AutomationCoordinator.Instance.HasActiveWork)))
            return false;

        if (IsHiddenToBackground) RestoreMainWindow();
        _warn(_window, Localization.Get("任务尚未结束。请先取消或等待任务完成，再退出文件盒子。"));
        return true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // 已经在退出、或系统正在结束会话：绝不再弹询问。
        if (_exiting || _sessionEnding)
        {
            return;
        }

        var behavior = _settings.Load().CloseBehavior;

        if (behavior == CloseBehavior.ExitDirectly)
        {
            if (BlockUnsafeExit()) { e.Cancel = true; return; }
            _exiting = true;
            return;
        }

        if (behavior == CloseBehavior.MinimizeToBackground)
        {
            e.Cancel = true;
            HideToBackground();
            return;
        }

        var result = _prompt.Prompt(_window);

        if (CloseChoicePlanner.ResolveRememberedBehavior(result) is { } remembered)
        {
            var settings = _settings.Load();
            settings.CloseBehavior = remembered;
            _settings.Save(settings);
        }

        if (CloseChoicePlanner.CancelsClose(result.Choice))
        {
            e.Cancel = true;

            if (result.Choice == CloseChoice.KeepInBackground)
            {
                HideToBackground();
            }

            return;
        }

        if (BlockUnsafeExit()) { e.Cancel = true; return; }
        _exiting = true;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _exiting = true;
        CompleteShutdown();
    }

    /// <summary>Windows 注销 / 关机：不弹询问，直接清掉后台组件。</summary>
    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e) => HandleSessionEnding();

    /// <summary>
    /// <see cref="OnSessionEnding"/> 的实际动作。抽出来是为了让自检能在
    /// 无法真正触发系统注销的情况下验证"不弹询问 + 清理后台组件"。
    /// </summary>
    internal void HandleSessionEnding()
    {
        _sessionEnding = true;
        _exiting = true;

        DisposeFloatingWidget();
        DisposeTray();
    }

    /// <summary>隐藏主窗口到后台。**托盘图标建不出来时绝不隐藏**（那会变成幽灵进程）。</summary>
    private bool HideToBackground()
    {
        if (!EnsureTray())
        {
            _warn(
                _window,
                "无法创建托盘图标，后台运行不可用，窗口将保持打开。\n\n"
                + "你仍然可以直接关闭窗口退出程序。");

            return false;
        }

        _restoreState = _window.WindowState == WindowState.Minimized
            ? WindowState.Normal
            : _window.WindowState;

        _window.Hide();
        IsHiddenToBackground = true;
        return true;
    }

    /// <summary>把主窗口恢复到用户看得见、能操作的状态（托盘「打开」/ 点气泡都会走它）。</summary>
    public void RestoreMainWindow()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (!_window.IsVisible)
            {
                _window.Show();
            }

            // 恢复保存下来的 WindowState（收进后台前可能是最大化，也可能是普通）。
            if (_window.WindowState == WindowState.Minimized || _restoreState == WindowState.Maximized)
            {
                _window.WindowState = _restoreState;
            }

            _window.Activate();

            // 从隐藏恢复时窗口不一定被系统提到最前：短暂置顶再取消是唯一可靠的做法。
            _window.Topmost = true;
            _window.Topmost = false;
        }
        catch (Exception)
        {
            // 恢复失败也不该崩：用户还可以从任务栏点
        }

        IsHiddenToBackground = false;
    }

    /// <summary>彻底退出：绕过关闭询问，取消通知任务、销毁图标、关掉所有窗口。</summary>
    public void ExitApplication()
    {
        if (_disposed || _exiting)
        {
            return;
        }

        if (BlockUnsafeExit()) return;
        _exiting = true;

        try
        {
            _window.Close();
        }
        catch (Exception)
        {
            // 关不掉就直接走关停流程
        }

        CompleteShutdown();
    }

    private void CompleteShutdown()
    {
        DisposeFloatingWidget();
        DisposeTray();

        if (Application.Current is { } app)
        {
            app.SessionEnding -= OnSessionEnding;
        }

        if (_shutdownInvoked)
        {
            return;
        }

        _shutdownInvoked = true;

        try
        {
            // Application.Shutdown() 会关掉其余窗口（含帮助），
            // 由 _exiting 标志保证它们不再弹关闭询问。
            _shutdown();
        }
        catch (Exception)
        {
        }
    }

    // ───────────────────────── 后台组件 ─────────────────────────

    private bool EnsureTray()
    {
        if (_tray is { IsCreated: true })
        {
            return true;
        }

        try
        {
            _tray?.Dispose();
        }
        catch (Exception)
        {
        }

        _tray = null;

        try
        {
            var tray = _trayFactory();

            tray.OpenRequested += OnTrayOpen;
            tray.HelpRequested += OnTrayHelp;
            tray.ExitRequested += OnTrayExit;

            _tray = tray;
        }
        catch (Exception)
        {
            _tray = null;
        }

        return _tray is { IsCreated: true };
    }

    private void DisposeTray()
    {
        var tray = _tray;
        _tray = null;

        if (tray is null)
        {
            return;
        }

        try
        {
            tray.OpenRequested -= OnTrayOpen;
            tray.HelpRequested -= OnTrayHelp;
            tray.ExitRequested -= OnTrayExit;
            tray.Dispose();
        }
        catch (Exception)
        {
        }
    }

    private void DisposeFloatingWidget()
    {
        _floating?.Dispose();
        _floating = null;
    }

    // ───────────────────────── 托盘动作 ─────────────────────────

    private void OnTrayOpen() => RestoreMainWindow();

    private void OnTrayHelp()
    {
        RestoreMainWindow();
        OpenHelp();
    }

    private void OnTrayExit() => ExitApplication();

    private void OpenHelp()
    {
        try
        {
            _openHelp();
        }
        catch (Exception)
        {
        }
    }

    private static void DefaultWarn(Window owner, string message)
        => MessageBox.Show(owner, message, "文件盒子", MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _window.Closing -= OnClosing;
            _window.Closed -= OnClosed;
        }
        catch (Exception)
        {
        }

        if (Application.Current is { } app)
        {
            app.SessionEnding -= OnSessionEnding;
        }

        DisposeFloatingWidget();
        DisposeTray();

    }
}
