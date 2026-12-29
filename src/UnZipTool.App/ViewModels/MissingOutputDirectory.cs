namespace UnZipTool.App.ViewModels;

/// <summary>
/// 用户**显式输入 / 选择**的输出目录不存在时的提醒入口，由视图注入。
///
/// 与 <see cref="IOutputConflictProvider"/> 同一套模式：
/// · 未注册时（单元测试 / 无界面宿主）不拦截，保持既有"自动创建目录"的行为；
/// · 注册后（真实界面）在操作开始前提醒"未找到对应文件夹"，由用户决定是否新建。
///
/// 应用自动填的**默认输出目录**（打开压缩包时的「包名_解压后」）不经过这里 ——
/// 它不存在时仍按既有逻辑自动创建，不受本提醒影响。
/// </summary>
public interface IMissingOutputDirectoryProvider
{
    /// <summary>
    /// 提醒"未找到对应文件夹"。
    /// </summary>
    /// <param name="directory">用户给出的目标目录。</param>
    /// <param name="operation">操作动词（如"解压"），用于组织文案。</param>
    /// <returns>
    /// <see langword="true"/> 表示用户确认新建该目录并继续；
    /// <see langword="false"/> 表示取消本次操作（不写入任何文件）。
    /// </returns>
    bool ConfirmCreateDirectory(string directory, string operation);
}
