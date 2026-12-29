using System.Windows;
using System.Windows.Controls;

namespace UnZipTool.App;

public partial class MainWindow
{
    internal bool AutoExtractPageActive { get; private set; }

    private AutoExtractView? _autoExtractView;
    private AutoExtractWindow? _autoExtractWindow;
    private bool _autoExtractSizeChangedHooked;

    internal void ShowAutoExtractPage()
    {
        if (VisualTheme != AppVisualTheme.Minimal)
        {
            _autoExtractWindow?.Close();
            ShowApplicationPage("autoExtract", GetApplicationPage("autoExtract"));
            return;
        }
        // This is a page-to-page transition, not a return to the workspace.
        // Restoring its saved focus here can leave a focus ring on the old nav item.
        HideApplicationPage(restoreWorkspaceFocus: false);

        _autoExtractWindow?.Close();

        // 确保与处理记录页互斥
        HideProcessingRecordsPage();

        EnsureAutoExtractView();
        if (_autoExtractView is null) return;

        if (!EditorialShell.Children.Contains(_autoExtractView))
        {
            Grid.SetRow(_autoExtractView, 1);
            Grid.SetColumn(_autoExtractView, 1);
            EditorialShell.Children.Add(_autoExtractView);
        }

        _autoExtractView.Visibility = Visibility.Visible;
        MainGrid.Visibility = Visibility.Collapsed;
        AutoExtractPageActive = true;

        UpdateAutoExtractNavState(true);
        SyncAutoExtractLayout();
        SyncFeatureNavigation();

        Dispatcher.BeginInvoke(() =>
        {
            if (AutoExtractPageActive)
                _autoExtractView.MoveFocus(new System.Windows.Input.TraversalRequest(
                    System.Windows.Input.FocusNavigationDirection.First));
        });

        if (!_autoExtractSizeChangedHooked)
        {
            SizeChanged += (_, _) =>
            {
                if (AutoExtractPageActive)
                {
                    SyncAutoExtractLayout();
                }
            };
            _autoExtractSizeChangedHooked = true;
        }
    }

    internal void HideAutoExtractPage()
    {
        if (!AutoExtractPageActive && (_autoExtractView is null || _autoExtractView.Visibility != Visibility.Visible))
        {
            return;
        }

        AutoExtractPageActive = false;
        if (_autoExtractView is not null)
        {
            _autoExtractView.Visibility = Visibility.Collapsed;
        }

        // 只有在历史记录未激活且非原生场景时才恢复 MainGrid 可见
        if (!ProcessingRecordsPageActive && !SceneActive)
        {
            MainGrid.Visibility = Visibility.Visible;
        }

        UpdateAutoExtractNavState(false);
        RestoreModeTabSelection();
        SyncFeatureNavigation();
    }

    private void EnsureAutoExtractView()
    {
        if (_autoExtractView is not null) return;
        _autoExtractView = new AutoExtractView(isInline: true)
        {
            RequestHide = HideAutoExtractPage
        };
    }

    private void UpdateAutoExtractNavState(bool active)
    {
        if (active)
        {
            // 进入智能解压独立页时取消四个模式 tab 的选中（不修改 VM 模式），允许再次点击返回工作区
            ExtractModeTab.IsChecked = false;
            CreateModeTab.IsChecked = false;
            ConvertModeTab.IsChecked = false;
            ImageModeTab.IsChecked = false;
        }
    }

    internal void SyncAutoExtractLayout()
    {
        if (_autoExtractView is null) return;
        var wide = MinimalWideTier;
        _autoExtractView.Margin = wide ? new Thickness(56, 36, 20, 16) : new Thickness(20, 24, 20, 16);
        _autoExtractView.MaxWidth = 1100d;
        _autoExtractView.HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    internal void SyncAutoExtractVisualLayout()
    {
        if (VisualTheme != AppVisualTheme.Minimal)
        {
            if (_autoExtractView is null || (!AutoExtractPageActive
                && !EditorialShell.Children.Contains(_autoExtractView))) return;
            if (_autoExtractView is not null)
            {
                if (EditorialShell.Children.Contains(_autoExtractView))
                {
                    EditorialShell.Children.Remove(_autoExtractView);
                }
                _autoExtractView.Visibility = Visibility.Collapsed;
            }
            AutoExtractPageActive = false;
            if (!ProcessingRecordsPageActive && !SceneActive)
            {
                MainGrid.Visibility = Visibility.Visible;
            }
            UpdateAutoExtractNavState(false);
            RestoreModeTabSelection();
            return;
        }

        if (AutoExtractPageActive && _autoExtractView is not null)
        {
            if (!EditorialShell.Children.Contains(_autoExtractView))
            {
                Grid.SetRow(_autoExtractView, 1);
                Grid.SetColumn(_autoExtractView, 1);
                EditorialShell.Children.Add(_autoExtractView);
            }
            _autoExtractView.Visibility = Visibility.Visible;
            MainGrid.Visibility = Visibility.Collapsed;
            UpdateAutoExtractNavState(true);
            SyncAutoExtractLayout();
        }
        else if (_autoExtractView is not null)
        {
            _autoExtractView.Visibility = Visibility.Collapsed;
            if (!ProcessingRecordsPageActive && !SceneActive)
            {
                MainGrid.Visibility = Visibility.Visible;
            }
        }
    }

    internal void OpenAutoExtractWindow()
    {
        if (_autoExtractWindow is { IsLoaded: true })
        {
            _autoExtractWindow.Activate();
            return;
        }

        _autoExtractWindow = new AutoExtractWindow { Owner = this };
        _autoExtractWindow.Closed += (_, _) => _autoExtractWindow = null;
        _autoExtractWindow.Show();
    }

}
