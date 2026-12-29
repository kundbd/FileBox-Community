using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace UnZipTool.App.Background;

internal sealed class GalaxyBackdropAnimator : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TranslateTransform _drift;
    private readonly Star[] _stars;

    private bool _disabled;
    private bool _closing;
    private bool _systemShuttingDown;
    private bool _renderReady = true;
    private bool _themeIsGalaxy;
    private bool _windowVisible = true;
    private bool _windowMinimized;
    private bool _isBusy;

    /// <summary>
    /// 构造。
    /// </summary>
    /// <param name="drift">照片层的平移变换（调用方负责把它挂到元素上）。</param>
    /// <param name="stars">需要低频呼吸的星点及其相位。</param>
    internal GalaxyBackdropAnimator(TranslateTransform drift, IReadOnlyList<Star> stars)
    {
        _drift = drift ?? throw new ArgumentNullException(nameof(drift));
        _stars = [.. stars];

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(DynamicBackdropPolicy.FrameIntervalMilliseconds),
        };

        _timer.Tick += (_, _) => Advance(_clock.Elapsed.TotalSeconds);
    }

    internal readonly record struct Star(Action<double> SetOpacity, double Phase, double BaseOpacity);

    internal bool IsRunning => _timer.IsEnabled;

    internal int Ticks { get; private set; }

    /// <summary>最近一次暂停的原因；空串表示正在运行（或尚未判定）。</summary>
    internal string SuspendReason { get; private set; } = string.Empty;

    internal (double X, double Y) Drift => (_drift.X, _drift.Y);

    /// <summary>
    /// 轨道旋转角（度，0~360，逆时针为正）。4.0 起卫星主题的圆环用它驱动。
    ///
    /// 为什么挂在同一个驱动器上而不是再写一个计时器：驱动器的**启停与复位**
    /// 已经覆盖了「主题切走 / 最小化 / 隐藏 / 忙碌 / 关闭 / 系统关机 / 用户关掉开关」
    /// 七种情况，并且全部可单测。卫星只需要"多一路角度输出"，
    /// 另起一套计时器就会多一份漏停的机会（需求明确要求不能常驻 Rendering）。
    /// </summary>
    internal double Angle { get; private set; }

    /// <summary>角度输出（界面侧把它写进 RotateTransform.Angle；非卫星主题为 null）。</summary>
    internal Action<double>? AngleSink { get; set; }

    internal bool EnabledByUser { get; set; }

    internal bool ThemeIsGalaxy
    {
        get => _themeIsGalaxy;
        set => _themeIsGalaxy = value;
    }

    internal bool WindowVisible
    {
        get => _windowVisible;
        set => _windowVisible = value;
    }

    internal bool WindowMinimized
    {
        get => _windowMinimized;
        set => _windowMinimized = value;
    }

    internal bool IsBusy
    {
        get => _isBusy;
        set => _isBusy = value;
    }

    internal bool RenderCapable
    {
        get => _renderReady;
        set => _renderReady = value;
    }

    /// <summary>标记"窗口正在关闭"：从此不再启动定时器。</summary>
    internal void MarkClosing()
    {
        _closing = true;
        Evaluate();
    }

    /// <summary>标记"系统正在关机"：立即停表并清理。</summary>
    internal void MarkSystemShutdown()
    {
        _systemShuttingDown = true;
        Evaluate();
    }

    /// <summary>当前条件快照。</summary>
    internal BackdropConditions Conditions => new(
        EnabledByUser, _themeIsGalaxy, _windowVisible, _windowMinimized,
        _isBusy, _closing, _systemShuttingDown, _renderReady);

    /// <summary>
    /// 按当前条件同步启停。可以随意重复调用（幂等）。
    /// 返回"现在是否应该在跑"，便于调用方在同一个位置判断。
    /// </summary>
    internal bool Evaluate()
    {
        var conditions = Conditions;
        var should = !_disabled && DynamicBackdropPolicy.ShouldAnimate(conditions);
        SuspendReason = DynamicBackdropPolicy.SuspendReason(conditions);

        if (should == _timer.IsEnabled)
        {
            return should;
        }

        if (should)
        {
            _clock.Restart();
            _timer.Start();
        }
        else
        {
            _timer.Stop();

            // 停就停干净：位移与星光复位，下次进来从静止状态开始，
            // 不会出现"暂停期间停在偏了 12px 的位置"这种残影。
            ResetVisual();
        }

        return should;
    }

    internal void TickForTest(double seconds)
    {
        if (!IsRunning)
        {
            return;
        }

        AdvanceFrom(seconds);
    }

    /// <summary>释放：停表并解绑，窗口关闭时调用。</summary>
    public void Dispose()
    {
        _disabled = true;
        _timer.Stop();
        ResetVisual();
    }

    private void Advance(double seconds) => AdvanceFrom(seconds);

    private void AdvanceFrom(double seconds)
    {
        // ① 照片漂移：一个慢正弦，横纵相位错开，看不出"来回摆动"的机械感。
        var phase = seconds / DynamicBackdropPolicy.DriftPeriodSeconds * Math.PI * 2;
        _drift.X = Math.Sin(phase) * DynamicBackdropPolicy.MaxDrift;
        _drift.Y = Math.Cos(phase * 0.6) * (DynamicBackdropPolicy.MaxDrift * 0.5);

        // ② 星光：低频、小幅度、各星相位不同。只改 Opacity，不触发重新光栅化。
        var starPhase = seconds / DynamicBackdropPolicy.StarPeriodSeconds * Math.PI * 2;
        foreach (var star in _stars)
        {
            var wave = Math.Sin(starPhase + (star.Phase * Math.PI * 2));
            var opacity = star.BaseOpacity + (wave * 0.22);
            star.SetOpacity(Math.Clamp(opacity, 0.08, 0.92));
        }

        // ③ 轨道角度（只有卫星主题挂了 AngleSink）：匀速一圈 OrbitPeriodSeconds 秒。
        Angle = seconds / DynamicBackdropPolicy.OrbitPeriodSeconds * 360 % 360;
        AngleSink?.Invoke(Angle);

        Ticks++;
    }

    private void ResetVisual()
    {
        _drift.X = 0;
        _drift.Y = 0;
        Angle = 0;
        AngleSink?.Invoke(0);
        foreach (var star in _stars)
        {
            star.SetOpacity(star.BaseOpacity);
        }
    }
}
