namespace UnZipTool.App.Background;

/// <summary>关闭询问窗里用户点的是哪一个按钮。</summary>
internal enum CloseChoice
{
    /// <summary>保留在后台运行（隐藏主窗口，托盘可再打开）。</summary>
    KeepInBackground,

    /// <summary>退出程序。**这是"退出"，不是"确认保存"**。</summary>
    Exit,

    /// <summary>取消：什么都不做，窗口继续开着。</summary>
    Cancel,
}

/// <summary>关闭询问窗的结果：选了哪一个，以及要不要记住。</summary>
internal readonly record struct CloseChoiceResult(CloseChoice Choice, bool Remember);

/// <summary>
/// 关闭询问的**纯逻辑**：把"用户点了哪个按钮 + 有没有勾记住"翻译成
/// "要不要取消关闭"和"要不要把哪种行为写进设置"。
///
/// 抽成不依赖 WPF 的静态方法是为了能直接单测：
/// 记错一次就会让用户"关不掉的窗口"或"以为收进后台其实退出了"，都是很难复现的投诉。
///
/// 两条硬规则：
/// · 勾了「记住」但点了「取消」→ **不写设置**（取消只是这一次不想关，不是偏好）；
/// · 取消与保留后台都要 `Cancel = true`；只有「退出」才真的放行关闭。
/// </summary>
internal static class CloseChoicePlanner
{
    /// <summary>把选择翻译成要持久化的关闭行为；不该持久化时返回 <see langword="null"/>。</summary>
    public static CloseBehavior? ResolveRememberedBehavior(CloseChoiceResult result)
    {
        if (!result.Remember || result.Choice == CloseChoice.Cancel)
        {
            return null;
        }

        return result.Choice == CloseChoice.KeepInBackground
            ? CloseBehavior.MinimizeToBackground
            : CloseBehavior.ExitDirectly;
    }

    /// <summary>该选择是否要取消窗口关闭（取消与保留后台都要取消）。</summary>
    public static bool CancelsClose(CloseChoice choice)
        => choice is CloseChoice.Cancel or CloseChoice.KeepInBackground;

    /// <summary>该选择是否要真的退出程序。</summary>
    public static bool ExitsApplication(CloseChoice choice) => choice == CloseChoice.Exit;
}