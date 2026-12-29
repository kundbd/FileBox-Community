using System.Windows;
using System.Windows.Threading;

namespace UnZipTool.Tests;

// WPF allows one Application per process. Keep its dispatcher alive even
// when test classes run on different thread pool workers.
internal static class WpfTestApplication
{
    private static readonly Lazy<Dispatcher> Owner = new(Start);

    private static Dispatcher Start()
    {
        var initialized = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                var app = new UnZipTool.App.App { PasswordDialogOnly = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                initialized.SetResult(app.Dispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex) { initialized.TrySetException(ex); }
        }) { IsBackground = true, Name = "FileBox WPF tests" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return initialized.Task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    }

    internal static void Ensure() => _ = Owner.Value;
    internal static void Invoke(Action action) => Owner.Value.Invoke(action, DispatcherPriority.Normal);
}
