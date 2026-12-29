namespace UnZipTool.App;

/// <summary>
/// 点主窗口右上角关闭时的行为（持久化在 <c>settings.json</c>）。
///
/// ## 为什么需要它
///
/// 2.6 起主程序带后台组件（托盘图标和悬浮窗）。此时"关闭窗口"就不再等于
/// "退出程序"：用户可能只想把界面收起来。两种意图都合理，
/// 所以默认**每次问一次**，并把选择记到设置里，之后不再打扰。
///
/// 枚举按**字符串**写入 JSON（见 <see cref="AppSettings"/> 的 JsonOptions），
/// 用户手工看配置文件时能直接读出意思。
/// </summary>
public enum CloseBehavior
{
    /// <summary>每次关闭都询问一次（默认）。</summary>
    Ask = 0,

    /// <summary>保留在后台运行：隐藏主窗口，托盘图标可再打开。</summary>
    MinimizeToBackground = 1,

    /// <summary>直接退出程序：停掉通知任务、删除托盘图标、关闭所有窗口。</summary>
    ExitDirectly = 2,
}
