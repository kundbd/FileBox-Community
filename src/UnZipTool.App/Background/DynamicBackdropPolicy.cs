namespace UnZipTool.App.Background;

/// <summary>
/// 动态背景的运行条件（一个不可变快照）。
///
/// 把这些布尔量显式列出来，是为了让"什么时候该动、什么时候必须停"成为**纯函数**：
/// 只要构造条件就能断言结论，不需要真的把窗口最小化 / 触发系统关机。
/// </summary>
/// <param name="EnabledByUser">用户在设置里开启了「星河动态背景」。</param>
/// <param name="ThemeIsGalaxy">当前视觉主题是星河。只有星河有动态背景，其余主题绝不定时动画。</param>
/// <param name="WindowVisible">窗口当前可见（隐藏到托盘时为 false）。</param>
/// <param name="WindowMinimized">窗口已最小化。</param>
/// <param name="IsBusy">正在解压 / 压缩 / 转换（忙碌时不占用渲染资源）。</param>
/// <param name="IsClosing">窗口正在关闭。</param>
/// <param name="SystemShuttingDown">系统正在注销 / 关机。</param>
/// <param name="RenderCapable">渲染层已就绪（软件渲染 / 无合成时不动画）。</param>
internal readonly record struct BackdropConditions(
    bool EnabledByUser,
    bool ThemeIsGalaxy,
    bool WindowVisible,
    bool WindowMinimized,
    bool IsBusy,
    bool IsClosing,
    bool SystemShuttingDown,
    bool RenderCapable)
{
    /// <summary>最保守的一组条件：任何一项不满足都不会动画。</summary>
    internal static BackdropConditions Stopped { get; } =
        new(false, false, false, false, false, false, false, false);
}

/// <summary>
/// 动态背景的启停策略（纯逻辑，可单元测试）。
///
/// ## 为什么单独抽出策略
///
/// "最小化 / 隐藏 / 切换主题 / 关闭 / 后台 / 忙碌 / 系统关机 / 用户关掉动效" 这八种
/// 情况都要停，散在事件回调里迟早漏掉一种 —— 那种漏掉的后果是**后台一直占着
/// 合成线程**（用户会看到风扇转、笔记本掉电），而且很难复现。
///
/// 所以判定只有这一处，事件回调只负责把条件更新进来。
/// </summary>
internal static class DynamicBackdropPolicy
{
    /// <summary>当前条件是否允许动画。</summary>
    internal static bool ShouldAnimate(in BackdropConditions conditions)
        => conditions.EnabledByUser
           && conditions.ThemeIsGalaxy
           && conditions.WindowVisible
           && !conditions.WindowMinimized
           && !conditions.IsBusy
           && !conditions.IsClosing
           && !conditions.SystemShuttingDown
           && conditions.RenderCapable;

    /// <summary>暂停原因（用于自检输出 / 悬浮提示，空串表示可以动画）。</summary>
    internal static string SuspendReason(in BackdropConditions conditions)
    {
        if (ShouldAnimate(conditions))
        {
            return string.Empty;
        }

        if (!conditions.EnabledByUser) return "用户关闭了动态背景";
        if (!conditions.ThemeIsGalaxy) return "当前主题不是星河（其余主题不做定时动画）";
        if (!conditions.WindowVisible) return "窗口已隐藏";
        if (conditions.WindowMinimized) return "窗口已最小化";
        if (conditions.IsBusy) return "正在处理任务";
        if (conditions.IsClosing) return "窗口正在关闭";
        if (conditions.SystemShuttingDown) return "系统正在关机";
        return "渲染层不可用";
    }

    /// <summary>帧间隔：33ms ≈ 30fps。刻意不做 60fps —— 漂移是"几乎察觉不到"的运动。</summary>
    internal const int FrameIntervalMilliseconds = 67;

    /// <summary>照片层的最大水平 / 垂直漂移（DIP）。小幅度是"缓慢漂移"而非"背景在跑"。</summary>
    internal const double MaxDrift = 14;

    /// <summary>一个完整漂移周期（秒）。</summary>
    internal const double DriftPeriodSeconds = 24;

    /// <summary>星光的低频周期（秒）：每颗星用不同相位错开，避免整片同步闪烁。</summary>
    internal const double StarPeriodSeconds = 7;

    /// <summary>
    /// 轨道旋转一圈的时间（秒）。比漂移快一些 —— 参考图里的环是"看得出来在转"，
    /// 但又不能快到让人分心，21 秒一圈约等于每 6 秒走 100°。
    /// </summary>
    internal const double OrbitPeriodSeconds = 21;
}
