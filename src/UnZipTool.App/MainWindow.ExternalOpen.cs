using System.Windows;

namespace UnZipTool.App;

public partial class MainWindow
{
    internal bool CanAcceptExternalRequest => IsLoaded && !_viewModel.IsBusy;
    internal async Task HandleExternalRequestAsync(CommandRequest request)
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (request.Action == CommandAction.CompressWithGui)
        {
            CreateModeTab.IsChecked = true;
            _viewModel.IsCreateMode = true;
            _viewModel.AddSourcePaths([request.Path!]);
        }
        else if (request.Action == CommandAction.OpenWithGui)
        {
            _viewModel.IsCreateMode = false;
            _viewModel.IsExtractMode = true;
            await _viewModel.LoadFilesAsync([request.Path!]);
        }
    }
}
