using System;
using System.Windows;
using UnZipTool.App.ViewModels;

namespace UnZipTool.App;

/// <summary>
/// 「处理记录」独立窗口：包装可复用的 <see cref="ProcessingRecordsView"/>。
/// 其他主题仍沿用独立窗口；清简主题使用主窗口内独立页面。
/// </summary>
internal sealed class ProcessingRecordsWindow : Window
{
    private readonly ProcessingRecordsView _view;

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        MinimalWindowStyle.Apply(this);
    }

    internal ProcessingRecordsWindow(MainViewModel model)
    {
        Title = "处理记录";
        Width = 940;
        Height = 580;
        MinWidth = 700;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DataContext = model;

        _view = new ProcessingRecordsView(model, isInline: false)
        {
            RequestClose = Close
        };
        Content = _view;

        Closed += OnClosed;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _view.Detach();
    }
}
