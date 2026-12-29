using System.Windows;
using UnZipTool.App.Background;

namespace UnZipTool.App;

public partial class MainWindow
{
    private void AttachBackdropHooks()
    {
        Closed += (_, _) =>
        {
            StopOrbitalBackdrop();
            SystemParameters.StaticPropertyChanged -= OnBackdropSystemPreferenceChanged;
            if (Application.Current is { } app) app.SessionEnding -= OnSessionEnding;
        };

        StateChanged += (_, _) => SynchronizeGalaxyWindowState();
        IsVisibleChanged += (_, _) => SynchronizeGalaxyWindowState();
        SystemParameters.StaticPropertyChanged += OnBackdropSystemPreferenceChanged;

        // 无界面宿主（少量测试直接构造窗口）可能没有 Application：
        // 系统会话事件只是"再多一层保险"，取不到就跳过，绝不让构造抛异常。
        if (Application.Current is { } app)
        {
            app.SessionEnding += OnSessionEnding;
        }
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // 系统注销 / 关机：立即停表并复位，不要留着一个还在跑的定时器
        GalaxyBackdrop?.MarkSystemShutdown();
        OrbitAnimator?.MarkSystemShutdown();
    }

    private void OnBackdropSystemPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => Dispatcher.InvokeAsync(SynchronizeGalaxyWindowState);

    internal void SynchronizeGalaxyWindowState()
    {
        SynchronizeBackdropAnimator(GalaxyBackdrop);

        // 卫星的轨道旋转用同一个驱动器类型与同一套条件（含"用户关掉动态背景"这一项）。
        SynchronizeBackdropAnimator(OrbitAnimator);
    }

    private void SynchronizeBackdropAnimator(GalaxyBackdropAnimator? animator)
    {
        if (animator is not { } target) return;
        target.WindowVisible = IsVisible;
        target.WindowMinimized = WindowState == WindowState.Minimized;
        target.IsBusy = _viewModel.IsBusy;
        target.RenderCapable = SystemParameters.ClientAreaAnimation;
        target.Evaluate();
    }
}
