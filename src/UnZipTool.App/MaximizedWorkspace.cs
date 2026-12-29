using System.Runtime.InteropServices;

namespace UnZipTool.App;

/// <summary>
/// 无框主窗口（<c>WindowStyle="None"</c> + WindowChrome）最大化时的**工作区边界**。
///
/// ## 为什么必须自己处理（根因）
///
/// 本窗口是无框窗口，WindowChrome 的 WM_NCCALCSIZE 把整扇窗都算作客户区
/// （最大化时不内缩），而 USER32 仍按"标准边框 + 标题栏"给最大化预留尺寸：
/// 实测 2560×1600 / 150% 下最大化后的窗口矩形是 (-10,-10)-(2570,1610)（2580×1620 物理像素），
/// 比显示器每边多 10px，并且**完全无视任务栏工作区**（0,0-2560,1528）。
/// 后果是 <c>EditorialShell</c> 最后一行 —— 各主题的底部导航 —— 落在任务栏之后 / 屏幕之外，
/// 用户看到的就是"最大化后底部导航整条消失"。
///
/// ## 做法
///
/// 在 WM_GETMINMAXINFO(0x0024) 里按**当前显示器的工作区**改写 ptMaxPosition / ptMaxSize：
/// <c>MonitorFromWindow(MONITOR_DEFAULTTONEAREST)</c> → <c>GetMonitorInfo</c> →
/// <c>ptMaxPosition = rcWork − rcMonitor</c>（显示器相对坐标）、<c>ptMaxSize = rcWork</c> 尺寸。
/// 与微软 WPF 团队的官方样例（Maximizing window with WindowStyle=None, considering Taskbar）一致。
///
/// ## 物理像素 vs DIP（这里最容易写错）
///
/// WM_GETMINMAXINFO 的 lParam 与 GetMonitorInfo 的 rcWork / rcMonitor **属于同一个坐标空间**
/// （进程 DPI 感知下就是物理像素），两边直接对拷，**不做任何 DIP 换算**：
/// 把 rcWork 先除以 DpiScale 再写回去，或反过来，都会让最大化窗口缩到 2/3 / 撑出屏幕。
/// WPF 的 <c>SystemParameters.WorkArea</c> 是 DIP 且**只反映主屏**，本类刻意不用它，
/// 也不用任何"主屏 WorkArea 常量"去做 MaxWidth / MaxHeight —— 那只约束 WPF 布局尺寸，
/// 改不了 (-10,-10) 的窗口位置，多屏 / 异 DPI 下必然错。
/// DIP 只在自检里出现：把物理矩形换算到窗口客户区坐标后，才能与控件布局矩形比较。
///
/// ## 每条消息重算，不做缓存
///
/// 窗口可能被拖到另一台显示器再最大化，DPI 也可能已经变化，
/// 所以每次 WM_GETMINMAXINFO 都重新走一遍 MonitorFromWindow + GetMonitorInfo。
/// 钩子内**不抛异常**：任何一步失败都原样返回 false，退回系统默认行为。
/// </summary>
internal static class MaximizedWorkspace
{
    /// <summary>WM_GETMINMAXINFO：窗口被最大化 / 拉伸前，系统向窗口索取尺寸上限。</summary>
    internal const int WmGetMinMaxInfo = 0x0024;

    private const int MonitorDefaultToNearest = 2;

    /// <summary>物理像素矩形（屏幕坐标）；GetMonitorInfo / GetWindowRect / WM_GETMINMAXINFO 同空间。</summary>
    internal readonly record struct PhysicalRect(int Left, int Top, int Right, int Bottom)
    {
        internal int Width => Right - Left;
        internal int Height => Bottom - Top;
        internal bool IsEmpty => Width <= 0 || Height <= 0;
        public override string ToString() => $"({Left},{Top})-({Right},{Bottom})";
    }

    /// <summary>一台显示器：物理像素矩形 + 有效 DPI + 是否主屏。</summary>
    internal readonly record struct MonitorSnapshot(
        IntPtr Handle, PhysicalRect Monitor, PhysicalRect Work, uint DpiX, uint DpiY, bool Primary);

    // ───────────────────────── 查询 ─────────────────────────

    internal static bool TryGetWindowRect(IntPtr hwnd, out PhysicalRect rect)
    {
        rect = default;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var native))
        {
            return false;
        }

        rect = new PhysicalRect(native.Left, native.Top, native.Right, native.Bottom);
        return true;
    }

    /// <summary>客户区在屏幕上的物理像素矩形（无框窗口下与窗口矩形一致，但单独取更明确）。</summary>
    internal static bool TryGetClientRectOnScreen(IntPtr hwnd, out PhysicalRect rect)
    {
        rect = default;
        if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out var client))
        {
            return false;
        }

        var point = new NativePoint { X = 0, Y = 0 };
        if (!ClientToScreen(hwnd, ref point))
        {
            return false;
        }

        rect = new PhysicalRect(point.X, point.Y, point.X + client.Right, point.Y + client.Bottom);
        return true;
    }

    /// <summary>窗口所在显示器的工作区与显示器矩形（都是物理像素、虚拟屏坐标）。</summary>
    internal static bool TryGetWorkArea(IntPtr hwnd, out PhysicalRect work, out PhysicalRect monitor, out IntPtr monitorHandle)
    {
        work = default;
        monitor = default;
        monitorHandle = IntPtr.Zero;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var handle = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        return TryGetMonitorRect(handle, out monitor, out work, out monitorHandle);
    }

    internal static bool TryGetMonitorRect(IntPtr handle, out PhysicalRect monitor, out PhysicalRect work, out IntPtr monitorHandle)
    {
        monitor = default;
        work = default;
        monitorHandle = handle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var info = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
            if (!GetMonitorInfo(handle, ref info))
            {
                return false;
            }

            monitor = new PhysicalRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
            work = new PhysicalRect(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
            return true;
        }
        catch (Exception)
        {
            return false; // 钩子 / 自检共用：失败一律当"取不到"，不往上抛
        }
    }

    /// <summary>枚举所有显示器（自检报告多屏边界用；失败返回空表）。</summary>
    internal static IReadOnlyList<MonitorSnapshot> EnumerateMonitors()
    {
        var found = new List<MonitorSnapshot>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (handle, _, _, _) =>
            {
                if (TryGetMonitorRect(handle, out var monitor, out var work, out _))
                {
                    TryGetMonitorDpi(handle, out var dpiX, out var dpiY);
                    var info = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
                    var primary = GetMonitorInfo(handle, ref info) && (info.Flags & 1) != 0;
                    found.Add(new MonitorSnapshot(handle, monitor, work, dpiX, dpiY, primary));
                }

                return true;
            }, IntPtr.Zero);
        }
        catch (Exception)
        {
            found.Clear();
        }

        return found;
    }

    /// <summary>窗口"还原位置"（WINDOWPLACEMENT.rcNormalPosition，物理像素）：往返不漂移的凭据。</summary>
    internal static bool TryGetNormalPlacementRect(IntPtr hwnd, out PhysicalRect rect)
    {
        rect = default;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var placement = new NativeWindowPlacement { Length = Marshal.SizeOf<NativeWindowPlacement>() };
            if (!GetWindowPlacement(hwnd, ref placement))
            {
                return false;
            }

            rect = new PhysicalRect(
                placement.NormalPosition.Left, placement.NormalPosition.Top,
                placement.NormalPosition.Right, placement.NormalPosition.Bottom);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static bool TryGetMonitorDpi(IntPtr monitor, out uint dpiX, out uint dpiY)
    {
        dpiX = 96;
        dpiY = 96;
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out dpiX, out dpiY) == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>进程 DPI 感知级别（诊断用；取不到返回 Unknown）。</summary>
    internal static string DescribeDpiAwareness()
    {
        try
        {
            return GetProcessDpiAwareness(IntPtr.Zero, out var awareness) == 0
                ? awareness switch
                {
                    0 => "Unaware",
                    1 => "System",
                    2 => "PerMonitor",
                    _ => "Unknown(" + awareness + ")",
                }
                : "Unknown";
        }
        catch (Exception)
        {
            return "Unknown";
        }
    }

    // ───────────────────────── 写入 ─────────────────────────

    /// <summary>
    /// 把 lParam 指向的 MINMAXINFO 改写成"当前显示器的工作区"。
    /// 返回 true 表示已经写入；调用方保留 WPF 后续最小尺寸限制处理。
    /// </summary>
    internal static (int Width, int Height) QueryMinimumTrackSize(IntPtr hwnd)
    {
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMinMaxInfo>());
        try
        {
            Marshal.StructureToPtr(default(NativeMinMaxInfo), pointer, false);
            SendMessage(hwnd, WmGetMinMaxInfo, IntPtr.Zero, pointer);
            var info = Marshal.PtrToStructure<NativeMinMaxInfo>(pointer);
            return (info.MinTrackSize.X, info.MinTrackSize.Y);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    internal static bool ApplyMaximizedWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        if (hwnd == IntPtr.Zero || lParam == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (!TryGetWorkArea(hwnd, out var work, out var monitor, out _) || work.IsEmpty)
            {
                return false;
            }

            var info = Marshal.PtrToStructure<NativeMinMaxInfo>(lParam);

            // 显示器相对坐标（不是虚拟桌面绝对坐标）：副屏在负坐标 / 非 (0,0) 时这是关键
            info.MaxPosition.X = work.Left - monitor.Left;
            info.MaxPosition.Y = work.Top - monitor.Top;
            info.MaxSize.X = work.Width;
            info.MaxSize.Y = work.Height;

            // ptMaxTrackSize 是"手动拖拽"的上限：只能抬高到不小于最大化尺寸，绝不能调小，
            // 否则会连正常拉伸 / 跨屏拖动一起限制掉。
            if (info.MaxTrackSize.X < info.MaxSize.X)
            {
                info.MaxTrackSize.X = info.MaxSize.X;
            }

            if (info.MaxTrackSize.Y < info.MaxSize.Y)
            {
                info.MaxTrackSize.Y = info.MaxSize.Y;
            }

            // 第三个参数 false：结构体里没有需要释放的引用类型；true 会被理解成 DestroyStructure
            Marshal.StructureToPtr(info, lParam, false);
            return true;
        }
        catch (Exception)
        {
            return false; // 钩子内绝不抛：失败就退回系统默认
        }
    }

    // ───────────────────────── 原生互操作 ─────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    /// <summary>MINMAXINFO：5 个 POINT，顺序不能错。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWindowPlacement
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public NativePoint MinPosition;
        public NativePoint MaxPosition;
        public NativeRect NormalPosition;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr hwnd, ref NativeWindowPlacement placement);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("shcore.dll")]
    private static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);
}
