using System.Windows;
using System.Windows.Interop;

namespace UnZipTool.App;

public partial class MainWindow
{
    private HwndSource? _maximizedBoundsSource;
    private HwndSourceHook? _maximizedBoundsHook;

    internal bool MaximizedBoundsHookAttached => _maximizedBoundsSource is not null;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        AttachMaximizedBoundsHook();
    }

    protected override void OnClosed(EventArgs e)
    {
        DetachMaximizedBoundsHook();
        base.OnClosed(e);
    }

    internal void SetMaximizedBoundsHookEnabled(bool enabled)
    {
        if (enabled)
        {
            AttachMaximizedBoundsHook();
        }
        else
        {
            DetachMaximizedBoundsHook();
        }
    }

    private void AttachMaximizedBoundsHook()
    {
        if (_maximizedBoundsSource is not null)
        {
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var source = HwndSource.FromHwnd(handle);
        if (source is null)
        {
            return;
        }

        _maximizedBoundsHook = OnMaximizedBoundsMessage; // 字段持有委托：不能被 GC 掉
        source.AddHook(_maximizedBoundsHook);
        _maximizedBoundsSource = source;
    }

    private void DetachMaximizedBoundsHook()
    {
        var source = _maximizedBoundsSource;
        var hook = _maximizedBoundsHook;
        _maximizedBoundsSource = null;
        _maximizedBoundsHook = null;

        if (source is null || hook is null)
        {
            return;
        }

        try
        {
            source.RemoveHook(hook);
        }
        catch (Exception)
        {
            // 窗口关闭时 HwndSource 可能已经销毁：摘钩子失败不影响退出
        }
    }

    private IntPtr OnMaximizedBoundsMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmSettingChange = 0x001A;
        if (msg == WmSettingChange && AppTheme.CurrentMode == AppThemeMode.System
            && AppTheme.IsSystemDark() != AppTheme.CurrentIsDark)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (IsLoaded && AppTheme.CurrentMode == AppThemeMode.System
                    && AppTheme.IsSystemDark() != AppTheme.CurrentIsDark)
                {
                    App.ApplyTheme(AppThemeMode.System);
                    RefreshVisualLayout();
                }
            });
        }
        if (msg == MaximizedWorkspace.WmGetMinMaxInfo)
        {
            MaximizedWorkspace.ApplyMaximizedWorkArea(hwnd, lParam);
            // Keep WPF's processing of MinWidth/MinHeight and resize limits.
            // Its default unconstrained maximum leaves our work-area values intact.
        }

        return IntPtr.Zero;
    }
}
