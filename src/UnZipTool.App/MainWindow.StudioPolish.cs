using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UnZipTool.App;

public partial class MainWindow
{
    private void PolishStudioPages()
    {
        foreach(var tab in new[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab })
        {
            Remember(tab,Control.ForegroundProperty);
            tab.ClearValue(Control.ForegroundProperty); // Allow selected-state template colors to take effect.
        }
        // The same paper language applies to creation/conversion/progress pages.
        // 邮局柜台同样把标题换成"铭牌衬线"，压缩 / 文档 / 图片三页共用同一套柜台纸。
        Remember(EditorialWorkspaceTitle, TextBlock.FontFamilyProperty)
            .Set(TextBlock.FontFamilyProperty, new FontFamily(VisualTheme is AppVisualTheme.Paper or AppVisualTheme.PostOffice ? "Georgia, SimSun" : "Microsoft YaHei UI"));
        foreach(var card in MainGrid.Children.OfType<Border>())
        {
            Remember(card, Border.CornerRadiusProperty, Border.BorderBrushProperty, UIElement.EffectProperty)
                .Set(Border.CornerRadiusProperty, new CornerRadius(VisualTheme == AppVisualTheme.Desk ? 5 : VisualTheme == AppVisualTheme.Paper ? 1 : 2))
                .Set(Border.BorderBrushProperty, StudioBrush(StudioPaperLineKey)).Set(UIElement.EffectProperty, null);
        }
        var colors = new[] { "#B8DADD", "#E7CAA0", "#E0B4AA", "#CBDBA7", "#A9D4D1", "#D0B9D5", "#DDCBB1" };
        if(VisualTheme == AppVisualTheme.Desk)
        {
            var items = new System.Windows.Controls.Primitives.ButtonBase[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab, ProcessingRecordsButton, AppearanceButton, SettingsAboutButton };
            for(var i=0;i<items.Length;i++)
            {
                var color=(Color)ColorConverter.ConvertFromString(colors[i]);
                if(IsDarkPaletteActive()) color=Color.FromRgb((byte)(color.R*0.25),(byte)(color.G*0.25),(byte)(color.B*0.25));
                Remember(items[i], Control.BorderBrushProperty).Set(Control.BorderBrushProperty,new SolidColorBrush(color));
            }
        }
    }

    private Brush StudioPaperTexture()
    {
        return ThemeSurfaces.StudioTexture(StudioBrush(StudioPaperPanelKey), true, IsDarkPaletteActive());
    }

    private void PolishDeskMaterials()
    {
        Remember(ArchiveContentCard, Border.BackgroundProperty, Border.CornerRadiusProperty, UIElement.EffectProperty)
            .Set(Border.BackgroundProperty, StudioPaperTexture()).Set(Border.CornerRadiusProperty,new CornerRadius(2,8,3,3))
            .Set(UIElement.EffectProperty,new System.Windows.Media.Effects.DropShadowEffect { BlurRadius=10,ShadowDepth=3,Opacity=0.18,Color=Colors.Black });
        Remember(EditorialOutputPane, Border.BackgroundProperty, Border.CornerRadiusProperty, UIElement.EffectProperty)
            .Set(Border.BackgroundProperty, StudioPaperTexture()).Set(Border.CornerRadiusProperty,new CornerRadius(2))
            .Set(UIElement.EffectProperty,new System.Windows.Media.Effects.DropShadowEffect { BlurRadius=8,ShadowDepth=3,Opacity=0.16,Color=Colors.Black });
    }

    private void AddDeskFolderTab(Grid body)
    {
        var name = string.IsNullOrEmpty(_viewModel.ArchiveFilePath) ? Localization.Get("包内文件")
            : System.IO.Path.GetFileName(_viewModel.ArchiveFilePath);
        var tab = new Border { Background = StudioBrush(StudioPaperPanelKey), CornerRadius = new CornerRadius(10, 10, 0, 0),
            Padding = new Thickness(18, 8, 18, 8), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false,
            Child = new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = StudioBrush(StudioPaperInkKey) } };
        Grid.SetColumn(tab, 1); Grid.SetRow(tab, 0); body.Children.Add(tab);
        _referenceUndo.Add(() => body.Children.Remove(tab));
    }
    private void ApplyStudioPolish()
    {
        RefreshArchiveColumnLabels();
        Remember(EditorialCaptionDock, DockPanel.LastChildFillProperty).Set(DockPanel.LastChildFillProperty, false);
        StudioReparent(EditorialHeaderActions, EditorialCaptionDock, 0, 0);
        Remember(EditorialHeaderActions, DockPanel.DockProperty, MarginProperty, VerticalAlignmentProperty)
            .Set(DockPanel.DockProperty, Dock.Right).Set(MarginProperty, new Thickness(0, 0, 12, 0))
            .Set(VerticalAlignmentProperty, VerticalAlignment.Center);
        foreach(var icon in DescendantsOf(this).OfType<Controls.TechIcon>())
            Remember(icon, Controls.TechIcon.FlatProperty, Controls.TechIcon.ShowSurfaceProperty)
                .Set(Controls.TechIcon.FlatProperty, true).Set(Controls.TechIcon.ShowSurfaceProperty, false);
        PolishStudioPages();

        if (!StudioSceneActive) return;
        Remember(EntriesGrid, ScrollViewer.HorizontalScrollBarVisibilityProperty)
            .Set(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        // WPF can shrink fixed columns to the default 20 px minimum while a grid is reparented.
        // Explicit minima keep the size and timestamp readable even in a narrow workspace.
        Remember(EntriesGrid.Columns[0], DataGridColumn.MinWidthProperty)
            .Set(DataGridColumn.MinWidthProperty, StudioNarrow ? 118d : 160d);
        Remember(EntriesGrid.Columns[1], DataGridColumn.WidthProperty, DataGridColumn.MinWidthProperty)
            .Set(DataGridColumn.WidthProperty, new DataGridLength(84))
            .Set(DataGridColumn.MinWidthProperty, 84d);
        Remember(EntriesGrid.Columns[2], DataGridColumn.WidthProperty, DataGridColumn.MinWidthProperty)
            .Set(DataGridColumn.WidthProperty, new DataGridLength(144))
            .Set(DataGridColumn.MinWidthProperty, 144d);
        ArrangeStudioActions();
        if(VisualTheme == AppVisualTheme.Paper) ArrangePaperImport();
        else PolishDeskMaterials();
    }

    private void ArrangeStudioActions()
    {
        var row = ExtractActionRow();
        var original = row.Child;
        var actions = new StackPanel();
        row.Child = actions;
        _referenceUndo.Add(() => row.Child = original);
        foreach(var button in new[] { ExtractSelectedButton, BrowseOutputButton, ExtractDesktopButton, ExtractStartButton })
        {
            StudioReparent(button, actions, 0, 0);
            Remember(button, WidthProperty, MinWidthProperty, HorizontalAlignmentProperty, MarginProperty)
                .Set(WidthProperty, double.NaN).Set(MinWidthProperty, 0d)
                .Set(HorizontalAlignmentProperty, HorizontalAlignment.Stretch).Set(MarginProperty, new Thickness(0, 4, 0, 0));
        }
        Remember(BrowseOutputButton, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        var startLabel = new TextBlock { FontSize=15, Foreground=Brushes.White, FontWeight=FontWeights.SemiBold };
        startLabel.SetResourceReference(TextBlock.TextProperty,"开始解压");
        Remember(ExtractStartButton, ContentControl.ContentProperty).Set(ContentControl.ContentProperty, startLabel);
        Remember(row, Border.BackgroundProperty, Border.BorderThicknessProperty, Border.PaddingProperty)
            .Set(Border.BackgroundProperty, Brushes.Transparent).Set(Border.BorderThicknessProperty, new Thickness(0))
            .Set(Border.PaddingProperty, new Thickness(0));
    }

    private void ArrangePaperImport()
    {
        if(EditorialHero.Parent is not Grid body) return;
        var sidebar = new StackPanel { Margin = new Thickness(0, 0, StudioNarrow ? 12 : 18, 0) };
        Grid.SetRow(sidebar, 0); Grid.SetRowSpan(sidebar, 3); Grid.SetColumn(sidebar, 0);
        body.Children.Add(sidebar);
        _referenceUndo.Add(() => body.Children.Remove(sidebar));
        StudioReparent(DragArea, sidebar, 0, 0);
        StudioReparent(EditorialHero, sidebar, 0, 0);
        Remember(EditorialHero, MarginProperty).Set(MarginProperty, new Thickness(0));
        for(var i=1;i<EditorialHero.ColumnDefinitions.Count;i++)
            Remember(EditorialHero.ColumnDefinitions[i], ColumnDefinition.WidthProperty).Set(ColumnDefinition.WidthProperty, new GridLength(0));
        Remember(EditorialArchiveCard, Border.PaddingProperty).Set(Border.PaddingProperty, new Thickness(12));
        Remember(EditorialArchiveActions, WrapPanel.OrientationProperty, MarginProperty)
            .Set(WrapPanel.OrientationProperty, Orientation.Horizontal).Set(MarginProperty, new Thickness(0, 10, 0, 0));
        var browse=FindPaperBrowseButton();
        if(browse is not null) Remember(browse, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        Remember(DragArea, HeightProperty, MinHeightProperty, Border.BackgroundProperty, Border.BorderBrushProperty,
                Border.CornerRadiusProperty, MarginProperty, Border.PaddingProperty)
            .Set(HeightProperty, StudioNarrow ? 100d : 124d).Set(MinHeightProperty, 0d)
            .Set(Border.BackgroundProperty, StudioBrush(StudioAccentKey)).Set(Border.BorderBrushProperty, Brushes.Transparent)
            .Set(Border.CornerRadiusProperty, new CornerRadius(1)).Set(MarginProperty, new Thickness(0, 0, 0, 16))
            .Set(Border.PaddingProperty, new Thickness(14));
        if(DragArea.Child is Grid drop)
        {
            foreach(var child in drop.Children.OfType<FrameworkElement>().ToArray())
                Remember(child, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
            var title = new TextBlock { FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center };
            title.SetResourceReference(TextBlock.TextProperty, "选择文件");
            var hint = new TextBlock { FontSize = 12, Foreground = Brushes.White, Opacity = 0.85,
                Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            hint.SetResourceReference(TextBlock.TextProperty, "拖入压缩包");
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            content.Children.Add(title); content.Children.Add(hint); drop.Children.Add(content);
            _referenceUndo.Add(() => drop.Children.Remove(content));
        }
        Remember(EditorialWorkspaceTitle, TextBlock.TextProperty, TextBlock.FontFamilyProperty, TextBlock.FontSizeProperty)
            .Set(TextBlock.TextProperty, Localization.Get("解压文件")).Set(TextBlock.FontFamilyProperty, new FontFamily("Georgia, SimSun"))
            .Set(TextBlock.FontSizeProperty, StudioNarrow ? 32d : 56d);
    }
}
