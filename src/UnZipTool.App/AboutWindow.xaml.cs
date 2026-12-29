using System.Windows;

namespace UnZipTool.App;

/// <summary>
/// 「关于 / 设置」独立弹窗（薄包装）：实际视图与交互逻辑由 <see cref="SettingsView"/> 承载。
/// </summary>
public partial class AboutWindow : Window
{
    /// <summary>内部承载的 SettingsView 实例。</summary>
    public SettingsView SettingsView => View;

    public AboutWindow()
    {
        InitializeComponent();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        MinimalWindowStyle.Apply(this);
    }

    /// <summary>极简主题图标适配，转发给 View 执行。</summary>
    internal void ApplyMinimalAppIcon() => View?.ApplyMinimalAppIcon();

    /// <summary>让主题内的“设置 / 关于”入口直接落到真实设置页。</summary>
    internal void SelectSettingsPane() => View?.SelectSettingsPane();

    /// <summary>转发 FindName 到内部 View，兼容依赖特定控件名的测试与 QA。</summary>
    public new object FindName(string name) => (View?.FindName(name) ?? base.FindName(name))!;
}
