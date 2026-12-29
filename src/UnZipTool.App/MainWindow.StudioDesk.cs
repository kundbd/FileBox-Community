using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UnZipTool.App;

public partial class MainWindow
{
    /// <summary>桌面文件场景的导航与材质（任何尺寸都执行，含窄屏回退）。</summary>
    private void ApplyDeskLayout(bool narrow)
    {
        ApplyDeskNavigation(narrow);

        if (!StudioSceneActive)
        {
            return;
        }

        ApplyDeskScene(narrow);
    }

    // ───────────────────────── 导航：左侧彩色文件夹标签 ─────────────────────────

    /// <summary>
    /// 左侧文件夹标签导航：`EditorialRail` 收窄成 152（窄档 128），
    /// 每个导航项是一张真实的文件夹标签（右上圆角、1px 纸线、选中变深青绿实心）。
    /// 宽度与高度都按"窗口最窄 820 × 640 也放得下"取值。
    /// </summary>
    private void ApplyDeskNavigation(bool narrow)
    {
        var railWidth = narrow ? 128d : 152d;
        Remember(EditorialShell.ColumnDefinitions[0], ColumnDefinition.WidthProperty)
            .Set(ColumnDefinition.WidthProperty, new GridLength(railWidth));
        Remember(EditorialRail, Border.BackgroundProperty, Border.BorderBrushProperty,
                Border.BorderThicknessProperty, Border.CornerRadiusProperty, Border.PaddingProperty,
                FrameworkElement.MarginProperty)
            .Set(Border.BackgroundProperty, Brushes.Transparent)
            .Set(Border.BorderBrushProperty, Brushes.Transparent)
            .Set(Border.BorderThicknessProperty, new Thickness(0))
            .Set(Border.CornerRadiusProperty, new CornerRadius(0))
            .Set(Border.PaddingProperty, new Thickness(0))
            .Set(FrameworkElement.MarginProperty, new Thickness(0));

        Remember(EditorialRailDock, DockPanel.LastChildFillProperty, FrameworkElement.MarginProperty)
            .Set(DockPanel.LastChildFillProperty, true)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 12, 0, 0));
        Remember(EditorialRailModes, StackPanel.OrientationProperty, DockPanel.DockProperty,
                FrameworkElement.MarginProperty, FrameworkElement.VerticalAlignmentProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Vertical)
            .Set(DockPanel.DockProperty, Dock.Top)
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
        Remember(EditorialRailBottom, StackPanel.OrientationProperty, DockPanel.DockProperty,
                FrameworkElement.MarginProperty, FrameworkElement.VisibilityProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Vertical)
            .Set(DockPanel.DockProperty, Dock.Top)
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(FrameworkElement.VisibilityProperty, Visibility.Collapsed);

        foreach (var text in EditorialRailBottom.Children.OfType<TextBlock>())
        {
            Remember(text, FrameworkElement.VisibilityProperty)
                .Set(FrameworkElement.VisibilityProperty, Visibility.Collapsed);
        }

        foreach (var button in new ButtonBase[] { ProcessingRecordsButton, AppearanceButton, SettingsAboutButton })
        {
            if (!ReferenceEquals(button.Parent, EditorialRailModes))
            {
                StudioReparent(button as FrameworkElement ?? button, EditorialRailModes,
                    EditorialRailModes.Children.Count, 0);
            }
        }

        var tabHeight = narrow ? 38d : 42d;
        foreach (var tab in new ButtonBase[]
                 {
                     ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab,
                     ProcessingRecordsButton, AppearanceButton, SettingsAboutButton,
                 })
        {
            Remember(tab, FrameworkElement.StyleProperty, Control.TemplateProperty,
                    FrameworkElement.HeightProperty, FrameworkElement.MinHeightProperty,
                    FrameworkElement.WidthProperty, FrameworkElement.MarginProperty,
                    FrameworkElement.HorizontalAlignmentProperty, Control.PaddingProperty,
                    Control.ForegroundProperty)
                .Set(FrameworkElement.StyleProperty, null)
                .Set(Control.TemplateProperty, FindResource(tab is RadioButton ? "DeskNavTemplate" : "DeskRailTemplate"))
                .Set(FrameworkElement.HeightProperty, tabHeight)
                .Set(FrameworkElement.MinHeightProperty, tabHeight)
                .Set(FrameworkElement.WidthProperty, double.NaN)
                .Set(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 4))
                .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch)
                .Set(Control.PaddingProperty, narrow ? new Thickness(10, 0, 6, 0) : new Thickness(14, 0, 8, 0))
                .Set(Control.ForegroundProperty, StudioBrush(StudioRailTabInkKey));
            StudioNavContent(tab, narrow ? 15 : 17, narrow ? 7 : 9, narrow ? 11 : 12, false);
        }
    }

    // ───────────────────────── 场景 ─────────────────────────

    /// <summary>
    /// 桌面文件场景的版式：顶部窄木托盘（真实投放区）+ 左侧文件夹标签 +
    /// 中央奶油纸张文件夹面板（文件列表）+ 右侧便签形输出与深青绿开始解压。
    /// </summary>
    private void ApplyDeskScene(bool narrow)
    {
        var host = CreateStudioHost();
        var root = new Grid { ClipToBounds = true };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });          // 木托盘
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        host.Children.Add(root);

        var margin = narrow ? new Thickness(12, 10, 12, 8) : new Thickness(22, 14, 22, 10);

        // ① 顶部窄浅木托盘：真实的拖放区（AllowDrop / 拖入 / 点击选择文件都在 DragArea 上）
        var tray = BuildDeskTray(narrow);
        Grid.SetRow(tray, 0);
        root.Children.Add(tray);

        // ② 左右两栏：文件夹标签 + 桌面文件
        var body = new Grid { Margin = margin };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(narrow ? 128 : 152) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(narrow ? 232 : 268) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                   // 压缩包卡片
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });              // 文件面板
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                   // 紧凑工具条
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        Remember(EditorialHero, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        Remember(EditorialHero, FrameworkElement.MarginProperty, FrameworkElement.VerticalAlignmentProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 10))
            .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
        StyleDeskArchiveChip();

        // 左列：真实的标签导航（整条 EditorialRail 搬进来，跨文件面板与工具条两行）
        StudioReparent(EditorialRail, body, 0, 0, 3, 1);
        AddDeskFolderTab(body);

        // 中列：奶油纸张文件夹面板（真实 DataGrid）+ 背后的极浅纸叠层
        BuildDeskPaperStack(body);
        StudioReparent(ArchiveContentCard, body, 1, 1);
        StyleDeskFilePanel();

        // 中列下方：紧凑的真实工具按钮（文件检查 / 文件助手）
        var utility = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        utility.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        utility.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(utility, 2);
        Grid.SetColumn(utility, 1);
        body.Children.Add(utility);
        StudioReparent(EditorialCheckCard, utility, 0, 0);
        StudioReparent(EditorialAssistantCard, utility, 0, 1);
        Remember(EditorialCheckCard, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
        Remember(EditorialAssistantCard, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
        CompactStudioUtilityCard(EditorialCheckCard, new CornerRadius(10), new Thickness(12, 10, 12, 10));
        CompactStudioUtilityCard(EditorialAssistantCard, new CornerRadius(10), new Thickness(12, 10, 12, 10));

        // 右列：便签形输出设置 + 深青绿开始解压
        var side = new Grid { Margin = new Thickness(narrow ? 12 : 18, 0, 0, 0) };
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // 输出设置
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                         // 开始解压
        Grid.SetColumn(side, 2);
        Grid.SetRowSpan(side, 3);
        body.Children.Add(side);

        StudioReparent(EditorialOutputPane, side, 0, 0);
        StyleDeskStickyNote();

        var actionRow = ExtractActionRow();
        StudioReparent(actionRow, side, 1, 0);
        Remember(actionRow, FrameworkElement.VerticalAlignmentProperty, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom)
            .Set(FrameworkElement.MarginProperty, new Thickness(0));
        Remember(EditorialOutputPane, FrameworkElement.MarginProperty, FrameworkElement.VerticalAlignmentProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
    }
    /// <summary>
    /// 顶部窄浅木托盘：一条木色底板，里面是真实的 <see cref="DragArea"/>
    /// （AllowDrop / DragLeave / MouseLeftButtonUp 与"拖入压缩包"提示全部保留），
    /// 左侧补一颗真实的「放入压缩包」按钮（沿用既有 BrowseArchiveButton_Click）。
    /// </summary>
    private Border BuildDeskTray(bool narrow)
    {
        var wood = new LinearGradientBrush();
        wood.StartPoint=new Point(0,0); wood.EndPoint=new Point(0,1);
        wood.GradientStops.Add(new GradientStop(Color.FromRgb(225,194,147),0));
        wood.GradientStops.Add(new GradientStop(Color.FromRgb(164,118,72),0.5));
        wood.GradientStops.Add(new GradientStop(Color.FromRgb(207,168,112),1));
        var tray = new Border { Background=wood, BorderBrush=new SolidColorBrush(Color.FromRgb(148,107,65)),
            BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(5), Padding=new Thickness(5),
            Height=narrow ? 72 : 88, Margin=new Thickness(narrow ? 140 : 174,12,narrow ? 256 : 308,0),
            Effect=new System.Windows.Media.Effects.DropShadowEffect { BlurRadius=8,ShadowDepth=3,Opacity=0.22 } };
        var content = new Grid { Background=StudioPaperTexture() };
        var text = new StackPanel { Orientation=Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Center, IsHitTestVisible=false };
        text.Children.Add(new Controls.TechIcon { Kind="Extract", Width=30, Height=30, Flat=true,ShowSurface=false,Margin=new Thickness(0,0,14,0),Foreground=StudioBrush(StudioPaperInkKey) });
        var labels=new StackPanel();
        labels.Children.Add(StudioLabel("放入压缩包", narrow ? 16 : 21,StudioBrush(StudioPaperInkKey),FontWeights.SemiBold));
        var hint=StudioLabel("或点击选择文件",11,StudioBrush(StudioPaperInkKey)); hint.Margin=new Thickness(0,5,0,0); labels.Children.Add(hint);text.Children.Add(labels);
        content.Children.Add(text);
        var oldChild=DragArea.Child; DragArea.Child=content; _referenceUndo.Add(()=>DragArea.Child=oldChild);
        var host=new Grid(); tray.Child=host;
        StudioReparent(DragArea,host,0,0);
        Remember(DragArea, HeightProperty,MinHeightProperty,MinWidthProperty,MarginProperty,Border.PaddingProperty,Border.BackgroundProperty,Border.BorderBrushProperty,Border.BorderThicknessProperty,Border.CornerRadiusProperty)
            .Set(HeightProperty,double.NaN).Set(MinHeightProperty,0d).Set(MinWidthProperty,0d).Set(MarginProperty,new Thickness(0))
            .Set(Border.PaddingProperty,new Thickness(2)).Set(Border.BackgroundProperty,StudioPaperTexture())
            .Set(Border.BorderBrushProperty,Brushes.Transparent).Set(Border.BorderThicknessProperty,new Thickness(0)).Set(Border.CornerRadiusProperty,new CornerRadius(2));
        _referenceUndo.Add(()=>tray.Child=null);
        return tray;
    }
    private void BuildDeskPaperStack(Grid body)
    {
        var stack = new Grid { Tag = StudioDecorTag, IsHitTestVisible = false, Margin = new Thickness(-7, -5, 7, 5) };
        stack.Children.Add(new Border { Background = IsDarkPaletteActive() ? StudioBrush(StudioRailTabKey) : new SolidColorBrush(Color.FromRgb(224,189,139)), BorderBrush = StudioBrush(StudioPaperLineKey),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(-5, -4, 5, 4) });
        stack.Children.Add(new Border { Background = StudioBrush(StudioPaperPanelKey), BorderBrush = StudioBrush(StudioPaperLineKey),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10) });
        Grid.SetRow(stack, 1); Grid.SetColumn(stack, 1); body.Children.Add(stack);
        _referenceUndo.Add(() => body.Children.Remove(stack));
    }
    private void StyleDeskFilePanel()
    {
        Remember(ArchiveContentCard, Border.CornerRadiusProperty, Border.BorderThicknessProperty,
                Border.BorderBrushProperty, Border.BackgroundProperty, Border.PaddingProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(10))
            .Set(Border.BorderThicknessProperty, new Thickness(1))
            .Set(Border.BorderBrushProperty, StudioBrush(StudioPaperLineKey))
            .Set(Border.BackgroundProperty, StudioBrush(StudioPaperPanelKey))
            .Set(Border.PaddingProperty, new Thickness(0));

        Remember(ArchiveTitleToolbar, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(16, 12, 16, 8));
        Remember(ArchiveBrowserToolbar, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(16, 0, 16, 8));
        Remember(EditorialArchiveCard, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(10, 0, 0, 0));
    }

    /// <summary>左列那张真实的压缩包卡片：奶油纸标签 + 10 圆角，窄栏里只留真实文件名与容量。</summary>
    private void StyleDeskArchiveChip()
    {
        Remember(EditorialArchiveCard, Border.CornerRadiusProperty, Border.BorderThicknessProperty,
                Border.BorderBrushProperty, Border.BackgroundProperty, Border.PaddingProperty,
                UIElement.EffectProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(10))
            .Set(Border.BorderThicknessProperty, new Thickness(1))
            .Set(Border.BorderBrushProperty, StudioBrush(StudioPaperLineKey))
            .Set(Border.BackgroundProperty, StudioBrush(StudioPaperPanelKey))
            .Set(Border.PaddingProperty, new Thickness(12, 10, 12, 10))
            .Set(UIElement.EffectProperty, null);

        if (EditorialArchiveCard.Child is not Grid grid)
        {
            return;
        }

        for (var index = 1; index < grid.ColumnDefinitions.Count; index++)
        {
            Remember(grid.ColumnDefinitions[index], ColumnDefinition.WidthProperty)
                .Set(ColumnDefinition.WidthProperty, new GridLength(0));
        }

        foreach (var graphic in grid.Children.OfType<Image>())
        {
            Remember(graphic, FrameworkElement.VisibilityProperty)
                .Set(FrameworkElement.VisibilityProperty, Visibility.Collapsed);
        }

        Remember(EditorialArchiveActions, FrameworkElement.MarginProperty, WrapPanel.OrientationProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 8, 0, 0))
            .Set(WrapPanel.OrientationProperty, Orientation.Vertical);
        Remember(ArchivePathBox, FrameworkElement.MarginProperty, Control.PaddingProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 6, 0, 0))
            .Set(Control.PaddingProperty, new Thickness(30, 0, 8, 0));
    }

    /// <summary>右侧便签形输出设置：奶油纸 + 10 圆角 + 一条深青绿顶边。</summary>
    private void StyleDeskStickyNote()
    {
        Remember(EditorialOutputPane, Border.CornerRadiusProperty, Border.BorderThicknessProperty,
                Border.BorderBrushProperty, Border.BackgroundProperty, Border.PaddingProperty,
                FrameworkElement.MarginProperty, FrameworkElement.MinWidthProperty,
                FrameworkElement.VisibilityProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(10))
            .Set(Border.BorderThicknessProperty, new Thickness(1))
            .Set(Border.BorderBrushProperty, StudioBrush(StudioPaperLineKey))
            .Set(Border.BackgroundProperty, StudioBrush(StudioPaperPanelKey))
            .Set(Border.PaddingProperty, new Thickness(14))
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(FrameworkElement.MinWidthProperty, 0d)

            // 输出面板的可见性在 XAML 里绑着 IsWideWorkspace：窄窗口下必须显式打开，
            // 否则"输出不可挤到窗口外"会退化成"输出直接消失"。
            .Set(FrameworkElement.VisibilityProperty, Visibility.Visible);

        Remember(EditorialOutputPath, FrameworkElement.HeightProperty, Control.PaddingProperty)
            .Set(FrameworkElement.HeightProperty, 30d)
            .Set(Control.PaddingProperty, new Thickness(9, 0, 9, 0));

        StudioActionButtons("DeskPrimaryTemplate", 46, 14);
    }
}
