using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace UnZipTool.App.Background;

/// <summary>
/// 桌面悬浮胶囊窗。
///
/// ## 位置模型（改这块之前先读这一段）
///
/// 唯一的真相是 <see cref="_capsuleAnchor"/>：**胶囊**（可见的那个 120×56 圆角条）
/// 左上角在屏幕上的位置（DIP）。窗口左上角是派生量：
/// <c>窗口 = 胶囊 - 胶囊在窗口内的偏移</c>，偏移由布局算出（见 <see cref="CapsuleOffset"/>）。
///
/// 为什么要这样绕一圈：展开时右侧工具面板比胶囊宽，WPF 会把胶囊在更宽的槽里重新居中，
/// 胶囊相对窗口的偏移从 14 变成 84。旧代码用写死的 +70 在这两个坐标系之间换算，
/// 只要 XAML 尺寸一改就静默错位；现在偏移永远从布局实测/推算，不再有魔法数字。
///
/// 吸附也只认胶囊：透明边距和投影越出屏幕没关系，胶囊必须完整留在工作区内。
/// </summary>
public partial class FloatingWidgetWindow : Window
{
    private readonly Func<FloatingTool, string[]?, Task> _action;
    private readonly Action _hide;
    private readonly Action _exit;
    private readonly Action<Point> _rememberPosition;
    private bool _allowClose;
    private bool _dispatching;
    private Point? _capsuleAnchor;
    private bool _dragging;
    private bool _menuOpen;

    internal FloatingWidgetWindow(Func<FloatingTool, string[]?, Task> action, Action hide, Action exit,
        Action<Point> rememberPosition)
    {
        _action = action;
        _hide = hide;
        _exit = exit;
        _rememberPosition = rememberPosition;
        InitializeComponent();
        Closing += OnClosing;
        Deactivated += (_, _) =>
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_allowClose && !IsActive && !_dragging && !_menuOpen) SetExpanded(false);
            }));
        };
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        Closed += (_, _) => SystemEvents.DisplaySettingsChanged -= DisplayChanged;
    }

    internal bool IsExpanded => ToolPanel.Visibility == Visibility.Visible;

    /// <summary>
    /// 把胶囊摆到指定的胶囊左上角（<paramref name="left"/>/<paramref name="top"/> 为空时落到工作区右下角）。
    /// 先收进工作区再按阈值贴边：重开、换分辨率、拔掉显示器之后都还能回到边上。
    /// </summary>
    internal void Place(double? left, double? top)
    {
        UpdateLayout();
        var area = WorkArea(left, top);
        var capsule = FloatingWidgetPlacement.Snap(
            FloatingWidgetPlacement.Clamp(left, top, CapsuleSize(), area), CapsuleSize(), area);
        _capsuleAnchor = capsule;
        var window = IsExpanded
            ? FloatingWidgetPlacement.ExpandedWindow(capsule, CapsuleSize(), CurrentSize(), CapsuleOffset(), area)
            : FloatingWidgetPlacement.CollapsedWindow(capsule, CapsuleOffset());
        Left = window.X;
        Top = window.Y;
    }

    internal void SetExpanded(bool expanded)
    {
        if (expanded == IsExpanded) return;
        var capsule = CapsulePosition();
        ToolPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ToolsButton.SetValue(AutomationProperties.NameProperty, expanded ? "收起工具" : "展开工具");
        UpdateLayout();
        var area = WorkArea(capsule.X, capsule.Y);
        Point window;
        if (expanded)
        {
            // 能放下就保持胶囊原地不动；贴边放不下时整体平移（收起会回到锚点，所以仍然贴边）
            window = FloatingWidgetPlacement.ExpandedWindow(capsule, CapsuleSize(), CurrentSize(), CapsuleOffset(), area);
        }
        else
        {
            var anchor = FloatingWidgetPlacement.Clamp(_capsuleAnchor?.X ?? capsule.X, _capsuleAnchor?.Y ?? capsule.Y,
                CapsuleSize(), area);
            _capsuleAnchor = anchor;
            window = FloatingWidgetPlacement.CollapsedWindow(anchor, CapsuleOffset());
        }
        Left = window.X;
        Top = window.Y;
    }

    /// <summary>
    /// 收起面板但**不让胶囊跳位**：拖动开始时用这个，而不是 <see cref="SetExpanded"/>。
    /// 展开贴边时胶囊被平移过，直接收起会先跳回边上，用户会觉得"刚抓住就弹走了"。
    /// </summary>
    internal void CollapseKeepingCapsule()
    {
        if (!IsExpanded) return;
        var capsule = CapsulePosition();
        ToolPanel.Visibility = Visibility.Collapsed;
        ToolsButton.SetValue(AutomationProperties.NameProperty, "展开工具");
        UpdateLayout();
        var window = FloatingWidgetPlacement.CollapsedWindow(capsule, CapsuleOffset());
        Left = window.X;
        Top = window.Y;
    }

    /// <summary>胶囊当前的屏幕左上角（DIP）。窗口还没落位时退回锚点。</summary>
    internal Point CapsulePosition()
    {
        var offset = CapsuleOffset();
        return double.IsFinite(Left) && double.IsFinite(Top)
            ? new Point(Left + offset.X, Top + offset.Y)
            : _capsuleAnchor ?? new Point(offset.X, offset.Y);
    }

    /// <summary>胶囊尺寸：以 XAML 的实际设置为准，布局没跑过时用常量兜底。</summary>
    internal Size CapsuleSize() => new(
        Capsule.Width > 0 ? Capsule.Width : FloatingWidgetPlacement.CapsuleSize.Width,
        Capsule.Height > 0 ? Capsule.Height : FloatingWidgetPlacement.CapsuleSize.Height);

    /// <summary>
    /// 胶囊在窗口内的偏移：优先取视觉树实测值，窗口还没挂上去时用布局推算值。
    /// 两者在自检里互相验证（<c>FloatingWidgetSelfTest</c>），XAML 改尺寸不会静默漂移。
    /// </summary>
    // SizeToContent 的窗口调整晚于当前事件；展开/收起当下视觉树仍可能保留旧槽宽。
    // 使用本次 Measure 的期望尺寸，避免拖动开始时读到上一帧的胶囊偏移。
    internal Point CapsuleOffset() => MeasuredCapsuleOffset();

    /// <summary>视觉树实测的胶囊偏移；窗口未加载或胶囊还没参与布局时返回 null。</summary>
    internal Point? CapsuleVisualOffset()
    {
        if (!IsLoaded || Capsule.ActualWidth <= 0 || Capsule.ActualHeight <= 0) return null;
        try
        {
            var offset = Capsule.TransformToAncestor(this).Transform(new Point(0, 0));
            return double.IsFinite(offset.X) && double.IsFinite(offset.Y) ? offset : null;
        }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>
    /// 按 XAML 布局推算的偏移 = 透明边距 + 胶囊在内容槽里的居中量。
    /// 收起时槽宽 = 胶囊宽（居中量 0），展开时槽宽 = 工具面板宽（120 → 260，居中量 70）。
    /// </summary>
    internal Point MeasuredCapsuleOffset()
    {
        if (Content is not FrameworkElement content)
            return new Point(FloatingWidgetPlacement.CapsuleMargin, FloatingWidgetPlacement.CapsuleMargin);
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var margin = content.Margin;
        var width = Capsule.Width > 0 ? Capsule.Width : FloatingWidgetPlacement.CapsuleSize.Width;
        var slot = content.DesiredSize.Width - margin.Left - margin.Right;
        return new Point(margin.Left + Math.Max(0, (slot - width) / 2), margin.Top);
    }

    private Size CurrentSize()
    {
        if (Content is FrameworkElement content)
        {
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return content.DesiredSize;
        }
        return new Size(148, 84);
    }

    private void ToggleTools(object sender, RoutedEventArgs e) => SetExpanded(!IsExpanded);

    private async void ToolClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<FloatingTool>(tag, out var tool))
            await DispatchAsync(tool, null);
    }

    internal async Task DispatchAsync(FloatingTool tool, string[]? files)
    {
        if (_dispatching || _allowClose) return;
        _dispatching = true;
        SetExpanded(false);
        try { await _action(tool, files); }
        catch (OperationCanceledException) { }
        catch (Exception) { MessageBox.Show("暂时无法打开这个功能，请从文件盒子主窗口重试。", "文件盒子"); }
        finally { _dispatching = false; }
    }

    private void ToolDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = !_dispatching && e.Data.GetDataPresent(DataFormats.FileDrop)
            && (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
        if (sender is Button button)
        {
            if (e.Effects == DragDropEffects.Copy) button.Background = new SolidColorBrush(Color.FromRgb(226, 237, 255));
            else button.ClearValue(Control.BackgroundProperty);
        }
    }

    private void ToolDragLeave(object sender, DragEventArgs e)
    {
        if (sender is Button button) button.ClearValue(Control.BackgroundProperty);
    }

    private async void ToolDrop(object sender, DragEventArgs e)
    {
        if (sender is Button button) button.ClearValue(Control.BackgroundProperty);
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (_dispatching || (e.AllowedEffects & DragDropEffects.Copy) == 0
            || sender is not Button { Tag: string tag }
            || !Enum.TryParse<FloatingTool>(tag, out var tool) || !FloatingWidgetPlacement.AcceptsFiles(tool)
            || !e.Data.GetDataPresent(DataFormats.FileDrop)
            || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        e.Effects = DragDropEffects.Copy;
        await DispatchAsync(tool, files);
    }

    private void DragCapsule(object sender, MouseButtonEventArgs e)
    {
        for (var source = e.OriginalSource as DependencyObject; source is not null; source = VisualTreeHelper.GetParent(source))
            if (source is ButtonBase) return;
        if (e.LeftButton != MouseButtonState.Pressed) return;
        e.Handled = true;
        try
        {
            _dragging = true;
            // 展开态拖动先收起（胶囊留在原处），拖的始终是同一个收起窗口：
            // 旧代码在展开态拖完按"展开窗口坐标 + 写死的 70"换算，松手位置会漂。
            CollapseKeepingCapsule();
            DragMove();
            var capsule = CapsulePosition();
            var snapped = FloatingWidgetPlacement.Snap(capsule, CapsuleSize(), WorkArea(capsule.X, capsule.Y));
            Place(snapped.X, snapped.Y);
            // 记住的是胶囊位置：展开/收起/重开都按同一个锚点摆，贴边状态不会丢。
            _rememberPosition(snapped);
        }
        catch (InvalidOperationException) { }
        finally { _dragging = false; }
    }

    private void OpenMenu(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = Capsule };
        var open = new MenuItem { Header = "打开文件盒子" };
        open.Click += async (_, _) => await DispatchAsync(FloatingTool.Extract, null);
        var hide = new MenuItem { Header = "隐藏悬浮窗" };
        hide.Click += (_, _) => _hide();
        var exit = new MenuItem { Header = "退出程序" };
        exit.Click += (_, _) => _exit();
        menu.Items.Add(open);
        menu.Items.Add(hide);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; if (!IsActive) SetExpanded(false); };
        menu.IsOpen = true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        Dispatcher.BeginInvoke(new Action(_hide));
    }

    internal void DisposeWindow()
    {
        _allowClose = true;
        Close();
    }

    private void DisplayChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || _allowClose) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_allowClose) return;
            var anchor = _capsuleAnchor ?? CapsulePosition();
            Place(anchor.X, anchor.Y);
        }));
    }

    private Rect WorkArea(double? left, double? top)
    {
        if (left is not { } x || top is not { } y || !double.IsFinite(x) || !double.IsFinite(y))
            return SystemParameters.WorkArea;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var point = new NativePoint
            {
                X = (int)Math.Clamp(x * dpi.DpiScaleX, int.MinValue, int.MaxValue),
                Y = (int)Math.Clamp(y * dpi.DpiScaleY, int.MinValue, int.MaxValue)
            };
            var handle = MonitorFromPoint(point, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (handle != IntPtr.Zero && GetMonitorInfo(handle, ref info))
                return new Rect(info.Work.Left / dpi.DpiScaleX, info.Work.Top / dpi.DpiScaleY,
                    (info.Work.Right - info.Work.Left) / dpi.DpiScaleX,
                    (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY);
        }
        catch (Exception) { }
        return SystemParameters.WorkArea;
    }

    /// <summary>自检用：胶囊当前所在显示器的工作区（DIP）。</summary>
    internal Rect CapsuleWorkArea() => WorkArea(CapsulePosition().X, CapsulePosition().Y);

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
