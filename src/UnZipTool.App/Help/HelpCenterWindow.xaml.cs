using System.Windows;

namespace UnZipTool.App.Help;

/// <summary>
/// 帮助中心独立弹窗（薄包装）：实际视图与交互逻辑由 <see cref="HelpCenterView"/> 承载。
/// </summary>
public partial class HelpCenterWindow : Window
{
    /// <summary>同时只允许一个帮助窗口。</summary>
    private static HelpCenterWindow? _current;

    /// <summary>内部承载的 HelpCenterView 实例。</summary>
    public HelpCenterView HelpCenterView => View;

    public HelpCenterWindow()
    {
        InitializeComponent();
    }

    /// <summary>打开帮助中心（单例兼容方法）。已经打开时只带到前台。</summary>
    /// <param name="owner">宿主窗口；主界面与托盘菜单都传主窗口。</param>
    public static void ShowFor(Window? owner)
    {
        if ((owner as MainWindow ?? owner?.Owner as MainWindow ?? Application.Current.MainWindow as MainWindow) is { } main)
        {
            main.ShowHelpPage();
            return;
        }

        if (_current is { IsLoaded: true } existing)
        {
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }

            existing.Activate();
            return;
        }

        var window = new HelpCenterWindow();

        if (owner is not null)
        {
            window.Owner = owner;
        }

        _current = window;

        try
        {
            window.ShowDialog();
        }
        finally
        {
            if (ReferenceEquals(_current, window))
            {
                _current = null;
            }
        }
    }

    /// <summary>转发 FindName 到内部 View，兼容依赖特定控件名的测试与 QA。</summary>
    public new object FindName(string name) => (View?.FindName(name) ?? base.FindName(name))!;
}
