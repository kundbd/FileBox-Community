using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace UnZipTool.App;

public partial class MainWindow
{
    internal bool ProcessingRecordsPageActive { get; private set; }

    private ProcessingRecordsView? _processingRecordsView;
    private bool _recordsSizeChangedHooked;

    internal void ShowProcessingRecordsPage()
    {
        HideApplicationPage();
        if (VisualTheme != AppVisualTheme.Minimal) return;

        // 确保与智能解压独立页互斥
        HideAutoExtractPage();

        _processingRecordsWindow?.Close();

        EnsureProcessingRecordsView();
        if (_processingRecordsView is null) return;

        if (!EditorialShell.Children.Contains(_processingRecordsView))
        {
            Grid.SetRow(_processingRecordsView, 1);
            Grid.SetColumn(_processingRecordsView, 1);
            EditorialShell.Children.Add(_processingRecordsView);
        }

        _processingRecordsView.Visibility = Visibility.Visible;
        MainGrid.Visibility = Visibility.Collapsed;
        ProcessingRecordsPageActive = true;

        UpdateProcessingRecordsNavState(true);
        SyncProcessingRecordsLayout();

        if (!_recordsSizeChangedHooked)
        {
            SizeChanged += (_, _) =>
            {
                if (ProcessingRecordsPageActive)
                {
                    SyncProcessingRecordsLayout();
                }
            };
            _recordsSizeChangedHooked = true;
        }
    }

    internal void HideProcessingRecordsPage()
    {
        if (!ProcessingRecordsPageActive && (_processingRecordsView is null || _processingRecordsView.Visibility != Visibility.Visible))
        {
            return;
        }

        ProcessingRecordsPageActive = false;
        if (_processingRecordsView is not null)
        {
            _processingRecordsView.Visibility = Visibility.Collapsed;
        }

        if (!AutoExtractPageActive && !SceneActive)
        {
            MainGrid.Visibility = Visibility.Visible;
        }

        UpdateProcessingRecordsNavState(false);
        RestoreModeTabSelection();
    }

    private void EnsureProcessingRecordsView()
    {
        if (_processingRecordsView is not null) return;
        _processingRecordsView = new ProcessingRecordsView(_viewModel, isInline: true)
        {
            RequestHide = HideProcessingRecordsPage
        };
    }

    private void UpdateProcessingRecordsNavState(bool active)
    {
        var historyIcon = DescendantsOf(ProcessingRecordsButton).OfType<Controls.TechIcon>().FirstOrDefault();
        if (historyIcon is not null)
        {
            historyIcon.Selected = active;
        }

        if (active)
        {
            ProcessingRecordsButton.Foreground = ResourceBrush("TextFillColorPrimaryBrush");
            // 进入历史记录时取消四tab IsChecked但不改VM模式，允许再次点击当前模式返回工作区
            ExtractModeTab.IsChecked = false;
            CreateModeTab.IsChecked = false;
            ConvertModeTab.IsChecked = false;
            ImageModeTab.IsChecked = false;
        }
        else
        {
            ProcessingRecordsButton.Foreground = ResourceBrush("WorkspaceRailInkBrush");
        }
    }

    private void RestoreModeTabSelection()
    {
        if (_viewModel is null) return;
        if (ExtractModeTab.IsChecked != true &&
            CreateModeTab.IsChecked != true &&
            ConvertModeTab.IsChecked != true &&
            ImageModeTab.IsChecked != true)
        {
            if (_viewModel.IsCreateMode) CreateModeTab.IsChecked = true;
            else if (_viewModel.IsConvertMode) ConvertModeTab.IsChecked = true;
            else if (_viewModel.IsImageMode) ImageModeTab.IsChecked = true;
            else ExtractModeTab.IsChecked = true;
        }
    }

    internal void SyncProcessingRecordsLayout()
    {
        if (_processingRecordsView is null) return;
        var wide = MinimalWideTier;
        _processingRecordsView.Margin = wide ? new Thickness(56, 36, 20, 16) : new Thickness(20, 24, 20, 10);
        _processingRecordsView.MaxWidth = 1100d;
        _processingRecordsView.HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    internal void SyncProcessingRecordsVisualLayout()
    {
        if (VisualTheme != AppVisualTheme.Minimal)
        {
            if (_processingRecordsView is null || (!ProcessingRecordsPageActive
                && !EditorialShell.Children.Contains(_processingRecordsView))) return;
            if (_processingRecordsView is not null)
            {
                if (EditorialShell.Children.Contains(_processingRecordsView))
                {
                    EditorialShell.Children.Remove(_processingRecordsView);
                }
                _processingRecordsView.Visibility = Visibility.Collapsed;
            }
            ProcessingRecordsPageActive = false;
            if (!AutoExtractPageActive && !SceneActive)
            {
                MainGrid.Visibility = Visibility.Visible;
            }
            UpdateProcessingRecordsNavState(false);
            RestoreModeTabSelection();
            return;
        }

        if (ProcessingRecordsPageActive && _processingRecordsView is not null)
        {
            if (!EditorialShell.Children.Contains(_processingRecordsView))
            {
                Grid.SetRow(_processingRecordsView, 1);
                Grid.SetColumn(_processingRecordsView, 1);
                EditorialShell.Children.Add(_processingRecordsView);
            }
            _processingRecordsView.Visibility = Visibility.Visible;
            MainGrid.Visibility = Visibility.Collapsed;
            UpdateProcessingRecordsNavState(true);
            SyncProcessingRecordsLayout();
        }
        else if (_processingRecordsView is not null)
        {
            _processingRecordsView.Visibility = Visibility.Collapsed;
            if (!AutoExtractPageActive && !SceneActive)
            {
                MainGrid.Visibility = Visibility.Visible;
            }
        }
    }
}
