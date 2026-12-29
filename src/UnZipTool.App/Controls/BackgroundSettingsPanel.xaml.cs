using System.Windows;
using System.Windows.Controls;
using UnZipTool.App.Background;

namespace UnZipTool.App.Controls;

/// <summary>
/// 「关闭主窗口时怎么做」+「悬浮窗」两组设置的**唯一**界面实现。
///
/// 被「关于 → 设置」与「帮助中心 → 设置与通知」两处宿主复用，
/// 所以持久化只写在这里一份：两处永远读同一份 <c>settings.json</c>。
///
/// 构造时会以编程方式写控件的 IsChecked，那会触发 Checked/Unchecked 回调；
/// 用 <c>_suppress</c> 挡住，避免"打开设置页就重写一遍设置"。
/// </summary>
public partial class BackgroundSettingsPanel : UserControl
{
    private readonly IAppSettingsStore _store;

    private bool _suppress;

    /// <summary>用默认（真实文件）设置存储创建面板。</summary>
    public BackgroundSettingsPanel()
        : this(new FileAppSettingsStore())
    {
    }

    /// <summary>
    /// 用指定设置存储创建面板（自检 / 测试注入内存实现）。
    ///
    /// internal：<see cref="IAppSettingsStore"/> 是内部接口，
    /// 而本类必须是 public（XAML 生成的另一半分部类是 public）。
    /// </summary>
    internal BackgroundSettingsPanel(IAppSettingsStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));

        InitializeComponent();
        Reload();
    }

    /// <summary>重新读一次设置并刷新控件（外部改动后调用）。</summary>
    public void Reload()
    {
        if (CloseAskRadio is null)
        {
            return;
        }

        _suppress = true;

        try
        {
            var settings = _store.Load();

            CloseAskRadio.IsChecked = settings.CloseBehavior == CloseBehavior.Ask;
            CloseBackgroundRadio.IsChecked = settings.CloseBehavior == CloseBehavior.MinimizeToBackground;
            CloseExitRadio.IsChecked = settings.CloseBehavior == CloseBehavior.ExitDirectly;

            FloatingWidgetCheck.IsChecked = settings.ShowFloatingWidget;
        }
        finally
        {
            _suppress = false;
        }
    }

    private void CloseBehavior_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || CloseAskRadio is null)
        {
            return;
        }

        var behavior = CloseBackgroundRadio.IsChecked == true
            ? CloseBehavior.MinimizeToBackground
            : CloseExitRadio.IsChecked == true
                ? CloseBehavior.ExitDirectly
                : CloseBehavior.Ask;

        var settings = _store.Load();
        settings.CloseBehavior = behavior;
        _store.Save(settings);
    }

    private void FloatingWidget_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || FloatingWidgetCheck is null) return;
        var settings = _store.Load();
        settings.ShowFloatingWidget = FloatingWidgetCheck.IsChecked == true;
        _store.Save(settings);
    }

}
