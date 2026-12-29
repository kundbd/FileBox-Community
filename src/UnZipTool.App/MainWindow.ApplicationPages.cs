using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media;
using UnZipTool.App.Help;

namespace UnZipTool.App;

public partial class MainWindow
{
    internal string? ActiveApplicationPage { get; private set; }
    private readonly Dictionary<string, FrameworkElement> _applicationPages = [];
    private readonly List<DependencyPropertySnapshot> _applicationPageShellRestore = [];
    private Grid? _applicationPageHost;
    private ContentControl? _applicationPageContent;
    private WrapPanel? _featurePageNavigation;
    private Button? _backToWorkbenchButton;
    private IInputElement? _workspaceFocus;
    private bool _applicationPagesCleanupHooked;
    private AdornerDecorator? _applicationPageDecorator;
    internal FrameworkElement? CurrentApplicationPage => _applicationPageContent?.Content as FrameworkElement;

    internal void ShowSettingsPage()
    {
        var page = GetApplicationPage("settings");
        ((SettingsView)page).SelectSettingsPane();
        ShowApplicationPage("settings", page);
    }

    internal void ShowThemePage()
    {
        var page = (ThemeGallery)GetApplicationPage("themes");
        page.Rebuild();
        ShowApplicationPage("themes", page);
    }

    internal void ShowHelpPage() => ShowApplicationPage("help", GetApplicationPage("help"));

    internal void ShowProcessingLogsPage()
    {
        if (VisualTheme == AppVisualTheme.Minimal) { ShowProcessingRecordsPage(); return; }
        ShowApplicationPage("logs", GetApplicationPage("logs"));
    }

    internal void ShowWorkflowPage()
    {
        var page = GetApplicationPage("workflow");
        if (page is WorkflowView wf) wf.RefreshPage();
        ShowApplicationPage("workflow", page);
    }

    internal void ShowSchedulerPage()
    {
        var page = GetApplicationPage("scheduler");
        if (page is TaskSchedulerView ts) ts.RefreshPage();
        ShowApplicationPage("scheduler", page);
    }

    internal AutomationCoordinator EnsureAutomationCoordinator()
    {
        return AutomationCoordinator.GetOrCreate(
            _viewModel.ArchiveService,
            _viewModel.ArchiveCreateService,
            _viewModel.ImageConverter,
            _viewModel.DocumentConverter);
    }

    private FrameworkElement GetApplicationPage(string key)
    {
        if (_applicationPages.TryGetValue(key, out var cached)) return cached;
        FrameworkElement page = key switch
        {
            "logs" => new ProcessingRecordsView(_viewModel, isInline: true) { RequestHide = HideApplicationPage, Margin = new Thickness(24) },
            "autoExtract" => new AutoExtractView(isInline: true) { RequestHide = HideApplicationPage },
            "settings" => new SettingsView { RequestBack = HideApplicationPage, IsPageMode = true },
            "themes" => new ThemeGallery(this) { RequestBack = HideApplicationPage },
            "help" => new HelpCenterView
            {
                RequestBack = HideApplicationPage,
                IsPageMode = true,
            },
            "workflow" => new WorkflowView(EnsureAutomationCoordinator(), isInline: true) { RequestHide = HideApplicationPage },
            "scheduler" => new TaskSchedulerView(EnsureAutomationCoordinator(), isInline: true) { RequestHide = HideApplicationPage },
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        _applicationPages.Add(key, page);
        if (!_applicationPagesCleanupHooked)
        {
            Closed += (_, _) =>
            {
                foreach (var disposable in _applicationPages.Values.OfType<IDisposable>()) disposable.Dispose();
                _applicationPages.Clear();
                if (AutomationCoordinator.IsInitialized) AutomationCoordinator.Instance.Dispose();
            };
            _applicationPagesCleanupHooked = true;
        }
        return page;
    }

    private void ShowApplicationPage(string key, FrameworkElement page)
    {
        if (ActiveApplicationPage is null) _workspaceFocus = Keyboard.FocusedElement;
        HideProcessingRecordsPage();
        HideAutoExtractPage();
        EnsureApplicationPageHost();
        RestoreApplicationPageShell();
        ActiveApplicationPage = key;
        _applicationPageContent!.Content = page;
        // Cancel the checked tab without changing the ViewModel's selected operation.
        // Clicking that operation again then reliably returns to the workspace.
        ExtractModeTab.IsChecked = false;
        CreateModeTab.IsChecked = false;
        ConvertModeTab.IsChecked = false;
        ImageModeTab.IsChecked = false;
        SyncApplicationPageShell();
        SyncFeatureNavigation();
        Dispatcher.BeginInvoke(() => page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
    }

    internal void HideApplicationPage() => HideApplicationPage(restoreWorkspaceFocus: true);

    private void HideApplicationPage(bool restoreWorkspaceFocus)
    {
        if (ActiveApplicationPage is null) return;
        ActiveApplicationPage = null;
        RestoreApplicationPageShell();
        if (_applicationPageContent is not null) _applicationPageContent.Content = null;
        // A collapsed page still participates in raw visual hit testing until it is detached.
        if (_applicationPageHost is not null) EditorialShell.Children.Remove(_applicationPageHost);
        RestoreModeTabSelection();
        if (restoreWorkspaceFocus)
        {
            if (_workspaceFocus is UIElement { IsVisible: true } target) target.Focus();
            else ExtractModeTab.Focus();
        }
        _workspaceFocus = null;
        SyncFeatureNavigation();
    }

    private void EnsureApplicationPageHost()
    {
        if (_applicationPageHost is not null)
        {
            if (_applicationPageHost.Parent is null) EditorialShell.Children.Add(_applicationPageHost);
            return;
        }
        _applicationPageHost = new Grid { Visibility = Visibility.Collapsed, Name = "ApplicationPageHost" };
        _applicationPageHost.SetResourceReference(Panel.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        _applicationPageHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _applicationPageHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _applicationPageContent = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        Grid.SetRow(_applicationPageContent, 1);
        _featurePageNavigation = new WrapPanel { HorizontalAlignment=HorizontalAlignment.Center, Margin=new Thickness(12,10,12,8), Visibility=Visibility.Collapsed };
        var workbench = new Button { Height=56, MinWidth=92, Margin=new Thickness(0,0,14,0) };
        workbench.SetResourceReference(ContentControl.ContentProperty, "工作台");
        workbench.SetResourceReference(StyleProperty,"SecondaryButton");workbench.Click+=(_,_)=>HideApplicationPage();_featurePageNavigation.Children.Add(workbench);
        foreach(var entry in WorkspaceTools)
        {
            var button=CreateFeatureNavigationButton(entry.Item1,entry.Item2);button.Width=176;
            _pageFeatureButtons.Add(button);_featurePageNavigation.Children.Add(button);
        }
        _applicationPageHost.Children.Add(_featurePageNavigation);
        _backToWorkbenchButton=new Button { Height=44,MinWidth=144,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(20,12,20,8),Visibility=Visibility.Collapsed };
        _backToWorkbenchButton.SetResourceReference(ContentControl.ContentProperty, "返回主界面");
        _backToWorkbenchButton.SetResourceReference(StyleProperty,"SecondaryButton");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_backToWorkbenchButton,"ReturnToMainView");
        _backToWorkbenchButton.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, "返回主界面");
        _backToWorkbenchButton.Click+=(_,_)=>HideApplicationPage();
        _applicationPageHost.Children.Add(_backToWorkbenchButton);

        _applicationPageDecorator = new AdornerDecorator { Child = _applicationPageContent };
        Grid.SetRow(_applicationPageDecorator,1);
        _applicationPageHost.Children.Add(_applicationPageDecorator);
        Panel.SetZIndex(_applicationPageHost, 10000);
        EditorialShell.Children.Add(_applicationPageHost);
    }

    private void RestoreApplicationPageShell()
    {
        for (var i = _applicationPageShellRestore.Count - 1; i >= 0; i--) _applicationPageShellRestore[i].Restore();
        _applicationPageShellRestore.Clear();
        if (_applicationPageHost is not null) _applicationPageHost.Visibility = Visibility.Collapsed;
    }

    private void SyncApplicationPageShell()
    {
        if (ActiveApplicationPage is null || _applicationPageHost is null) return;
        RestoreApplicationPageShell();
        foreach (var body in EditorialShell.Children.OfType<FrameworkElement>().Where(e => !ReferenceEquals(e, _applicationPageHost)
            && Grid.GetRow(e) >= 1 && !(VisualTheme == AppVisualTheme.Minimal && ReferenceEquals(e, EditorialRail))))
        {
            _applicationPageShellRestore.Add(new DependencyPropertySnapshot(body, [VisibilityProperty]).Set(VisibilityProperty, Visibility.Collapsed));
        }
        Grid.SetRow(_applicationPageHost, 1);
        Grid.SetRowSpan(_applicationPageHost, EditorialShell.RowDefinitions.Count - 1);
        Grid.SetColumn(_applicationPageHost, VisualTheme == AppVisualTheme.Minimal ? 1 : 0);
        Grid.SetColumnSpan(_applicationPageHost, VisualTheme == AppVisualTheme.Minimal ? 1 : 2);
        _applicationPageHost.Visibility = Visibility.Visible;
        _backToWorkbenchButton!.Visibility = ActiveApplicationPage is "logs" or "help" or "settings"
            ? Visibility.Visible : Visibility.Collapsed;
        _featurePageNavigation!.Visibility = VisualTheme != AppVisualTheme.Minimal
            && ActiveApplicationPage is "workflow" or "scheduler" or "autoExtract"
            ? Visibility.Visible : Visibility.Collapsed;
        if (_applicationPageContent?.Content is FrameworkElement page)
            MinimalWindowStyle.ApplyPage(page);
    }
}
