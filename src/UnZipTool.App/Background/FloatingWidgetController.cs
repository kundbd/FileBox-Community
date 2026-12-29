using System.Windows.Threading;

namespace UnZipTool.App.Background;

internal interface IFloatingWidgetController : IDisposable
{
    void Start();
}

internal sealed class FloatingWidgetController : IFloatingWidgetController
{
    private readonly Dispatcher _dispatcher;
    private readonly IAppSettingsStore _settings;
    private readonly Func<FloatingTool, string[]?, Task> _action;
    private readonly Action _exit;
    private bool _started;
    private bool _disposed;
    internal FloatingWidgetWindow? Window { get; private set; }

    internal FloatingWidgetController(Dispatcher dispatcher, IAppSettingsStore settings,
        Func<FloatingTool, string[]?, Task> action, Action exit)
    {
        _dispatcher = dispatcher;
        _settings = settings;
        _action = action;
        _exit = exit;
    }

    public void Start()
    {
        if (_disposed || _started) return;
        _started = true;
        AppSettings.Saved += OnSettingsSaved;
        Apply(_settings.Load());
    }

    private void OnSettingsSaved(AppSettings settings)
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;
        if (_dispatcher.CheckAccess()) Apply(settings);
        else _dispatcher.BeginInvoke(new Action(() => Apply(settings)));
    }

    internal void Apply(AppSettings settings)
    {
        if (_disposed) return;
        if (!settings.ShowFloatingWidget)
        {
            Window?.DisposeWindow();
            Window = null;
            return;
        }
        if (Window is not null) return;
        var window = new FloatingWidgetWindow(_action, Disable, _exit, point =>
        {
            // point 是吸附后的**胶囊**左上角（屏幕 DIP），不是窗口左上角 —— 语义见 AppSettings.FloatingWidgetLeft。
            var current = _settings.Load();
            current.FloatingWidgetLeft = point.X;
            current.FloatingWidgetTop = point.Y;
            _settings.Save(current);
        });
        Window = window;
        window.Place(settings.FloatingWidgetLeft, settings.FloatingWidgetTop);
        window.Show();
        window.Place(settings.FloatingWidgetLeft, settings.FloatingWidgetTop);
    }

    private void Disable()
    {
        var current = _settings.Load();
        current.ShowFloatingWidget = false;
        _settings.Save(current);
        Apply(current);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AppSettings.Saved -= OnSettingsSaved;
        Window?.DisposeWindow();
        Window = null;
    }
}
