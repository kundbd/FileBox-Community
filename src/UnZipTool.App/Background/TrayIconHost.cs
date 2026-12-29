using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;

namespace UnZipTool.App.Background;

/// <summary>
/// 托盘图标（本应用唯一的常驻系统入口）。
///
/// 抽成接口的原因：自检要能注入一个"不会真的出现在用户托盘里"的假实现，
/// 从而验证菜单动作（打开 / 帮助 / 退出）。
/// </summary>
internal interface ITrayIconHost : IDisposable
{
    /// <summary>图标是否真的注册成功。**为 false 时绝不能把主窗口隐藏成找不到的进程。**</summary>
    bool IsCreated { get; }

    /// <summary>左键单击 / 双击：打开文件盒子（恢复主窗口）。</summary>
    event Action? OpenRequested;

    /// <summary>托盘菜单「帮助」。</summary>
    event Action? HelpRequested;

    /// <summary>托盘菜单「退出」。</summary>
    event Action? ExitRequested;

}

/// <summary>
/// <see cref="ITrayIconHost"/> 的 Win32 实现：<c>Shell_NotifyIcon</c> + 主窗口的
/// <see cref="HwndSource"/> 消息钩子。
///
/// ## 为什么不用 WinForms 的 NotifyIcon
///
/// 本应用是纯 WPF，发布时 <c>StripUnusedWindowsForms</c> 会把 <c>System.Windows.Forms</c>
/// 从发布清单里摘掉（省约 9 MB）。一旦为托盘引入 <c>UseWindowsForms</c>，
/// 这个摘除就会失效、发布体积暴涨。所以这里直接用 shell32 的 API。
///
/// ## 图标来源
///
/// 用 <c>ExtractIconEx</c> 从**当前 exe** 里取出第一个图标 —— 也就是 csproj 里
/// <c>ApplicationIcon</c> 指定的 <c>Assets\app.ico</c>。这样单文件发布时也能拿到图标
/// （图标是 exe 的 Win32 资源，不依赖 exe 旁边还有没有 .ico 文件）。
///
/// ## 资源管理器重启
///
/// 资源管理器崩溃/重启后，托盘区被重建，**所有图标都会消失**。这里注册
/// <c>TaskbarCreated</c> 广播消息，收到后重新 <c>NIM_ADD</c>，否则用户会遇到
/// "程序在后台，但托盘没了、也打不开"的最坏情况。
/// </summary>
internal sealed class Win32TrayIcon : ITrayIconHost
{
    // ── Shell_NotifyIcon ──
    private const int NIM_ADD = 0x00000000;
    private const int NIM_MODIFY = 0x00000001;
    private const int NIM_DELETE = 0x00000002;
    private const int NIM_SETVERSION = 0x00000004;

    private const int NIF_MESSAGE = 0x00000001;
    private const int NIF_ICON = 0x00000002;
    private const int NIF_TIP = 0x00000004;
    private const int NIF_INFO = 0x00000010;
    private const int NIF_SHOWTIP = 0x00000080;

    private const int NIIF_INFO = 0x00000001;
    private const int NIIF_RESPECT_QUIET_TIME = 0x00000080;

    /// <summary>气泡静音：提示音由「提示音」开关单独控制，两者互不绑定。</summary>
    private const int NIIF_NOSOUND = 0x00000010;

    private const int NOTIFYICON_VERSION_4 = 4;

    // ── 回调事件（NOTIFYICON_VERSION_4：wParam 低 16 位是事件） ──
    private const int WM_USER = 0x0400;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int NIN_SELECT = WM_USER + 0;
    private const int NIN_KEYSELECT = WM_USER + 1;
    private const int NIN_BALLOONUSERCLICK = WM_USER + 5;

    /// <summary>托盘回调消息号：取 WM_APP 区间里的一个私有值，不会与窗口自身消息撞车。</summary>
    private const int WM_TRAY_CALLBACK = 0x8000 + 0x2710;

    private const int TrayIconId = 1;

    private static readonly IntPtr IDI_APPLICATION = new(32512);

    private readonly uint _taskbarCreated;
    private readonly Dispatcher? _dispatcher;
    private readonly IntPtr _hwnd;
    private HwndSource? _source;
    private IntPtr _hIcon = IntPtr.Zero;
    private bool _ownsIcon;
    private bool _iconAdded;
    private bool _disposed;

    /// <summary>在指定窗口的消息循环上创建托盘图标。</summary>
    /// <param name="window">已经 <c>Show()</c> 过的主窗口（要用它的 HWND）。</param>
    /// <param name="tooltip">鼠标悬停提示。</param>
    public Win32TrayIcon(Window window, string tooltip)
    {
        ArgumentNullException.ThrowIfNull(window);

        _dispatcher = window.Dispatcher;
        Tooltip = string.IsNullOrWhiteSpace(tooltip) ? "文件盒子" : tooltip.Trim();

        try
        {
            _hwnd = new WindowInteropHelper(window).Handle;
        }
        catch (Exception)
        {
            _hwnd = IntPtr.Zero;
        }

        if (_hwnd == IntPtr.Zero)
        {
            // 窗口还没建句柄（例如没有 Show 就构造）：宁可不注册，也不要把窗口隐藏成找不到的进程。
            return;
        }

        try
        {
            _source = HwndSource.FromHwnd(_hwnd);
        }
        catch (Exception)
        {
            _source = null;
        }

        if (_source is null)
        {
            return;
        }

        try
        {
            _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        }
        catch (Exception)
        {
            _taskbarCreated = 0;
        }

        _source.AddHook(WndProc);
        CreateIcon();
    }

    /// <summary>悬停提示。</summary>
    public string Tooltip { get; }

    /// <inheritdoc />
    public bool IsCreated => _iconAdded && !_disposed;

    /// <inheritdoc />
    public event Action? OpenRequested;

    /// <inheritdoc />
    public event Action? HelpRequested;

    /// <inheritdoc />
    public event Action? ExitRequested;

    private bool CreateIcon()
    {
        if (_hwnd == IntPtr.Zero || _source is null || _disposed)
        {
            return false;
        }

        if (_hIcon == IntPtr.Zero)
        {
            _hIcon = LoadAppIcon(out _ownsIcon);
        }

        try
        {
            var data = NewData();
            data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
            data.uCallbackMessage = WM_TRAY_CALLBACK;
            data.hIcon = _hIcon;
            data.szTip = Truncate(Tooltip, 127);

            _iconAdded = Shell_NotifyIcon(NIM_ADD, ref data);

            if (_iconAdded)
            {
                // 版本 4：回调的 wParam 直接是事件、lParam 是坐标，右键走 WM_CONTEXTMENU。
                var version = NewData();
                version.uVersion = NOTIFYICON_VERSION_4;
                Shell_NotifyIcon(NIM_SETVERSION, ref version);
            }
        }
        catch (Exception)
        {
            _iconAdded = false;
        }

        return _iconAdded;
    }

    private NotifyIconData NewData() => new()
    {
        cbSize = Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwnd,
        uID = TrayIconId,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_disposed)
        {
            return IntPtr.Zero;
        }

        if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
        {
            // 资源管理器重启：图标被清掉了，重新添加。
            _iconAdded = false;
            CreateIcon();
            return IntPtr.Zero;
        }

        if (msg != WM_TRAY_CALLBACK)
        {
            return IntPtr.Zero;
        }

        // VERSION_4 packs the event in LOWORD(lParam); wParam contains screen coordinates.
        var evt = (int)(lParam.ToInt64() & 0xFFFF);

        switch (evt)
        {
            case WM_LBUTTONUP:
            case WM_LBUTTONDBLCLK:
            case NIN_SELECT:
            case NIN_KEYSELECT:
                handled = true;
                Raise(OpenRequested);
                break;

            case WM_RBUTTONUP:
            case WM_CONTEXTMENU:
                handled = true;
                ShowMenu();
                break;
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 弹托盘菜单。
    ///
    /// 用 WPF 的 <see cref="ContextMenu"/> 而不是 <c>TrackPopupMenu</c>：
    /// 前者自己处理"点外面就收起"的捕获逻辑，后者要求先 <c>SetForegroundWindow</c>，
    /// 而主窗口在后台时往往收不到前台权限，菜单会赖着不收。
    /// </summary>
    private void ShowMenu()
    {
        var dispatcher = _dispatcher;

        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        void OpenMenu()
        {
            if (_disposed)
            {
                return;
            }

            var menu = new ContextMenu
            {
                Placement = PlacementMode.MousePoint,
                PlacementTarget = null,
            };

            menu.Items.Add(BuildItem("打开文件盒子", () => Raise(OpenRequested)));
            menu.Items.Add(BuildItem("帮助", () => Raise(HelpRequested)));
            menu.Items.Add(new Separator());
            menu.Items.Add(BuildItem("退出", () => Raise(ExitRequested)));

            menu.IsOpen = true;
        }

        try
        {
            dispatcher.BeginInvoke(new Action(OpenMenu));
        }
        catch (Exception)
        {
            // 与资源管理器竞争退出时可能失败，忽略
        }
    }

    private static MenuItem BuildItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static void Raise(Action? handler)
    {
        try
        {
            handler?.Invoke();
        }
        catch (Exception)
        {
            // 菜单 / 气泡动作失败不该把消息循环带崩
        }
    }

    /// <summary>
    /// 取应用图标：优先从当前 exe 的第一个图标资源里抽（就是 ApplicationIcon 指定的 app.ico），
    /// 失败时退回系统默认应用程序图标。
    /// </summary>
    private static IntPtr LoadAppIcon(out bool ownsIcon)
    {
        ownsIcon = false;

        try
        {
            var exe = Environment.ProcessPath;

            if (!string.IsNullOrWhiteSpace(exe))
            {
                var small = new IntPtr[1];

                if (ExtractIconEx(exe, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero)
                {
                    ownsIcon = true;
                    return small[0];
                }
            }
        }
        catch (Exception)
        {
            // 落到系统默认图标
        }

        try
        {
            return LoadIcon(IntPtr.Zero, IDI_APPLICATION);
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
    }

    private static string Truncate(string? value, int maxChars)
    {
        var text = (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= maxChars ? text : text[..maxChars];
    }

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
            if (_iconAdded && _hwnd != IntPtr.Zero)
            {
                var data = NewData();
                Shell_NotifyIcon(NIM_DELETE, ref data);
            }
        }
        catch (Exception)
        {
        }

        _iconAdded = false;

        try
        {
            _source?.RemoveHook(WndProc);
        }
        catch (Exception)
        {
        }

        _source = null;

        if (_ownsIcon && _hIcon != IntPtr.Zero)
        {
            try
            {
                DestroyIcon(_hIcon);
            }
            catch (Exception)
            {
            }
        }

        _hIcon = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public int dwState;
        public int dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public int uVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(int dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(
        string lpszFile,
        int nIconIndex,
        IntPtr[]? phiconLarge,
        IntPtr[]? phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string lpString);
}
