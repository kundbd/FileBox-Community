using System;
using System.Windows;

namespace UnZipTool.App;

/// <summary>
/// 「智能解压」独立窗口：包装可复用的 <see cref="AutoExtractView"/>。
/// 清简主题使用主窗口内独立内容页；其他主题或独立调用使用该窗口包装。
/// </summary>
internal sealed class AutoExtractWindow : Window
{
    private readonly AutoExtractView _view;

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        MinimalWindowStyle.Apply(this);
    }

    internal AutoExtractWindow()
    {
        Title = Localization.Get("智能解压");
        Width = 720;
        Height = 580;
        MinWidth = 560;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "ThemeSurfaceBrush");

        _view = new AutoExtractView(isInline: false)
        {
            RequestClose = Close
        };
        Content = _view;
    }
}
