using System.Windows;
using System.Windows.Controls;

namespace UnZipTool.App;

public partial class MainWindow
{
    private readonly List<(Grid Grid, RowDefinition Banner)> _artBanners = [];
    private readonly List<(DependencyObject Target, DependencyProperty Property, object Value)> _artGeometry = [];
    private Grid? _purpleUtilityHost;
    private bool _purpleUtilityActive;

    internal void RefreshVisualLayout()
    {
        var selection=CaptureFileSelections();
        RestoreVisualArtwork();
        ApplyVisualLayout();
        if (VisualTheme == AppVisualTheme.Screen && IsWideWorkspace)
            ApplyCatalogArtwork();
        if (VisualTheme == AppVisualTheme.Purple && IsWideWorkspace)
            ApplyPurpleUtilityRail();
        if (VisualTheme == AppVisualTheme.Space)
            ApplySpaceArtwork();
        ScheduleContentRowHeightAdjust();
        CommunityEditionLabel.Text = Localization.IsChinese ? "FileBox Community Edition" : "Community Edition";
        ThemeText.Localize(this);
        RestoreFileSelections(selection);
    }

    private (DataGrid Grid, object[] Items)[] CaptureFileSelections()
        => new[] { EntriesGrid, BatchEntriesGrid }.Where(g=>g is not null && g.SelectedItems.Count>0)
            .Select(g=>(g,g.SelectedItems.Cast<object>().ToArray())).ToArray();

    private void RestoreFileSelections((DataGrid Grid, object[] Items)[] selection)
    {
        if(selection.Length==0) return;
        void Restore()
        {
            if(!IsLoaded) return;
            foreach(var (grid,rows) in selection)
            {
                var available=grid.Items.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
                if(grid.SelectionMode==DataGridSelectionMode.Single)
                {
                    var row=rows.FirstOrDefault(available.Contains);
                    if(row is not null && !ReferenceEquals(grid.SelectedItem,row)) grid.SelectedItem=row;
                    continue;
                }
                var selected=grid.SelectedItems.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
                foreach(var item in rows)
                    if(available.Contains(item) && selected.Add(item)) grid.SelectedItems.Add(item);
            }
        }
        Restore();
        // Reparenting briefly removes the inherited DataContext; finish after queued binding transfers.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.DataBind,new Action(Restore));
    }

    private void RestoreVisualArtwork()
    {
        // 空间工作台的渐变背板 / 装饰是整层挂载的，先整层摘掉再重新决定是否挂
        RestoreSpaceArtwork();
        if (_purpleUtilityActive)
        {
            _purpleUtilityHost!.Children.Remove(EditorialRailDock);
            EditorialRail.Child = null;
            EditorialRail.Child = EditorialRailDock;
            _purpleUtilityActive = false;
        }
        foreach (var (grid, banner) in _artBanners) grid.RowDefinitions.Remove(banner);
        _artBanners.Clear();
        foreach (var (target, property, value) in _artGeometry)
        {
            if (value == DependencyProperty.UnsetValue) target.ClearValue(property);
            else target.SetValue(property, value);
        }
        _artGeometry.Clear();
    }

    private void ApplyPurpleUtilityRail()
    {
        if (_purpleUtilityHost is null)
        {
            _purpleUtilityHost = new Grid();
            _purpleUtilityHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            _purpleUtilityHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var strip = new StackPanel { Margin = new Thickness(0,12,0,0) };
            strip.SetResourceReference(Panel.BackgroundProperty,"WorkspaceCaptionBrush");
            var brand = new Image { Source=BrandIcon.Create(AppVisualTheme.Purple),Width=26,Height=26,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,4,0,22) };
            strip.Children.Add(brand);
            void Add(string kind,string label,RoutedEventHandler handler)
            {
                var icon = new Controls.TechIcon { Kind=kind,Width=22,Height=22 };
                icon.SetResourceReference(Controls.TechIcon.BackgroundProperty,"ControlFillColorDefaultBrush");
                icon.SetResourceReference(Controls.TechIcon.ForegroundProperty,"TextFillColorPrimaryBrush");
                var button = new Button { Content=icon,Width=30,Height=34,MinWidth=0,Padding=new Thickness(0),Margin=new Thickness(4,6,4,6) };
                button.SetResourceReference(FrameworkElement.StyleProperty,"SecondaryButton");
                button.ToolTip=Localization.Get(label);
                System.Windows.Automation.AutomationProperties.SetName(button,Localization.Get(label));
                button.Click+=handler;strip.Children.Add(button);
            }
            Add("Browse","浏览压缩包",BrowseArchiveButton_Click);
            Add("Help","帮助",Help_Click);
            _purpleUtilityHost.Children.Add(strip);
        }
        EditorialRail.Child=null;
        _purpleUtilityHost.Children.Add(EditorialRailDock);
        RememberArtwork(EditorialRailDock,Grid.ColumnProperty);
        Grid.SetColumn(EditorialRailDock,1);
        EditorialRail.Child=_purpleUtilityHost;
        _purpleUtilityActive=true;
        RememberArtwork(EditorialRailModes,FrameworkElement.WidthProperty);
        EditorialRailModes.Width=double.NaN;
        RememberArtwork(EditorialRailBottom,StackPanel.OrientationProperty);
        EditorialRailBottom.Orientation=Orientation.Vertical;
        foreach(var button in EditorialRailModes.Children.OfType<FrameworkElement>().Concat(EditorialRailBottom.Children.OfType<FrameworkElement>())
            .Where(child=>child is Button or RadioButton))
        {
            RememberArtwork(button,FrameworkElement.WidthProperty,FrameworkElement.MinWidthProperty);
            button.Width=double.NaN;button.MinWidth=0;
        }
    }

    private void RememberArtwork(DependencyObject target, params DependencyProperty[] properties)
    {
        foreach (var property in properties) _artGeometry.Add((target, property, target.ReadLocalValue(property)));
    }

    private void ApplyCatalogArtwork()
    {
        foreach (var (card, graphic) in new[]
        {
            (EditorialArchiveCard, ArchiveThemeGraphic), (EditorialCheckCard, CheckThemeGraphic),
            (EditorialAssistantCard, AssistantThemeGraphic),
        })
        {
            var grid = (Grid)card.Child;
            var banner = new RowDefinition { Height = new GridLength(84) };
            grid.RowDefinitions.Insert(0, banner);
            _artBanners.Add((grid, banner));
            foreach (var child in grid.Children.OfType<FrameworkElement>())
            {
                RememberArtwork(child, Grid.RowProperty);
                Grid.SetRow(child, Grid.GetRow(child) + 1);
            }
            RememberArtwork(graphic, Grid.RowSpanProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty,
                FrameworkElement.WidthProperty, FrameworkElement.HeightProperty,
                FrameworkElement.HorizontalAlignmentProperty, FrameworkElement.VerticalAlignmentProperty);
            Grid.SetRow(graphic, 0); Grid.SetRowSpan(graphic, 1);
            Grid.SetColumn(graphic, 0); Grid.SetColumnSpan(graphic, 2);
            graphic.Width = 144; graphic.Height = 80;
            graphic.HorizontalAlignment = HorizontalAlignment.Center;
            graphic.VerticalAlignment = VerticalAlignment.Center;
        }
    }
}
