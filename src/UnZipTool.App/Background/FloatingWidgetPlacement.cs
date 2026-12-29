using System.Windows;

namespace UnZipTool.App.Background;

internal enum FloatingTool { Extract, Compress, Document, Image, Assistant, Help }

/// <summary>
/// 悬浮窗的纯坐标计算：不碰窗口、不碰屏幕 API，可以脱离 UI 直接单元测试。
///
/// ## 坐标语义（改这块之前先读这一段）
///
/// 所有坐标都是**胶囊**左上角，不是窗口左上角。
///
/// 胶囊 = 用户看得见、抓得住的那个圆角条（XAML 里的 <c>Capsule</c>，120×56）。
/// 窗口 = 胶囊 + 一圈**完全透明**的外边距（<see cref="CapsuleMargin"/>）+ 投影。
/// 关键差别在于：展开时右侧工具面板更宽，胶囊会被 WPF 在更宽的槽里**重新居中**，
/// 于是胶囊相对窗口的偏移从 14 变成 84 —— 这正是旧代码里那个写死的"70"。
/// 现在偏移由布局算（见 <c>FloatingWidgetWindow.CapsuleOffset</c>），这里只接收偏移参数。
///
/// 透明边距与投影越出屏幕无所谓（用户看不见），但**胶囊必须留在工作区内**，
/// 否则用户抓不到悬浮窗。所以收进屏幕的计算一律以胶囊为准。
/// </summary>
internal static class FloatingWidgetPlacement
{
    /// <summary>贴边吸附阈值（DIP）。比旧版的 16 放宽，用户不用拖到严丝合缝也能吸附上。</summary>
    internal const double SnapThreshold = 32;

    /// <summary>胶囊四周的透明边距（与 FloatingWidgetWindow.xaml 的 StackPanel Margin 一致）。</summary>
    internal const double CapsuleMargin = 14;

    /// <summary>胶囊尺寸（与 XAML 里 Capsule 的 Width/Height 一致），仅在布局尚未跑过时兜底。</summary>
    internal static readonly Size CapsuleSize = new(120, 56);

    /// <summary>
    /// 把胶囊左上角收进工作区，并在距边缘 <see cref="SnapThreshold"/> 以内时吸附到边上。
    /// 工作区比胶囊还小时贴工作区左上角，宁可溢出也不让坐标变成负数跑到屏幕外。
    /// </summary>
    internal static Point Snap(Point capsule, Size capsuleSize, Rect area)
    {
        var p = Clamp(capsule.X, capsule.Y, capsuleSize, area);
        var right = Math.Max(area.Left, area.Right - capsuleSize.Width);
        var bottom = Math.Max(area.Top, area.Bottom - capsuleSize.Height);
        return new Point(
            Math.Abs(p.X - area.Left) <= SnapThreshold ? area.Left
            : Math.Abs(p.X - right) <= SnapThreshold ? right : p.X,
            Math.Abs(p.Y - area.Top) <= SnapThreshold ? area.Top
            : Math.Abs(p.Y - bottom) <= SnapThreshold ? bottom : p.Y);
    }

    /// <summary>
    /// 把胶囊左上角收进工作区；位置缺失或不是有限数时退回工作区右下角（留 24 DIP 余量）。
    /// </summary>
    internal static Point Clamp(double? left, double? top, Size size, Rect workArea)
    {
        var x = left is { } l && double.IsFinite(l) ? l : workArea.Right - size.Width - 24;
        var y = top is { } t && double.IsFinite(t) ? t : workArea.Bottom - size.Height - 24;
        return new Point(
            Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - size.Width)),
            Math.Clamp(y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - size.Height)));
    }

    /// <summary>收起状态下的窗口左上角：胶囊左上角减去透明边距。窗口比胶囊大出来的部分全是透明。</summary>
    internal static Point CollapsedWindow(Point capsule, Point capsuleOffset)
        => new(capsule.X - capsuleOffset.X, capsule.Y - capsuleOffset.Y);

    /// <summary>
    /// 展开状态下的窗口左上角。
    ///
    /// ① 能放下就保持胶囊原地不动（展开不该让胶囊跳一下）；
    /// ② 装不下（贴右/下边）就把整个窗口平移进工作区 —— 胶囊会跟着挪一点，
    ///    收起时会回到 <c>_capsuleAnchor</c> 记住的贴边位置，所以"展开收起仍贴边"成立；
    /// ③ 工作区比展开窗口还小（小屏）时两种约束会打架：胶囊是用户唯一能抓住的东西，
    ///    优先级高于面板，允许透明边距（甚至面板边缘几个像素）越界，也要让胶囊完整可见。
    /// </summary>
    internal static Point ExpandedWindow(Point capsule, Size capsuleSize, Size windowSize, Point capsuleOffset, Rect area)
    {
        // ② 先把窗口尽量收进工作区：面板可见优先
        var window = new Point(
            Math.Clamp(capsule.X - capsuleOffset.X, area.Left, Math.Max(area.Left, area.Right - windowSize.Width)),
            Math.Clamp(capsule.Y - capsuleOffset.Y, area.Top, Math.Max(area.Top, area.Bottom - windowSize.Height)));
        // ③ 收完之后胶囊若被挤出工作区（只有小屏会发生），按胶囊把它推回来
        var fitted = new Point(window.X + capsuleOffset.X, window.Y + capsuleOffset.Y);
        var visible = Clamp(fitted.X, fitted.Y, capsuleSize, area);
        return new Point(window.X + visible.X - fitted.X, window.Y + visible.Y - fitted.Y);
    }

    internal static bool AcceptsFiles(FloatingTool tool)
        => tool is FloatingTool.Extract or FloatingTool.Compress or FloatingTool.Document
            or FloatingTool.Image or FloatingTool.Assistant;
}
