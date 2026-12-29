using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
namespace UnZipTool.App;
public partial class MainWindow
{
    private readonly List<Action> _layoutRestore=[];
    private TextBlock? _railHeaderModes,_railHeaderEntries;
    internal void ApplyVisualLayout()
    {
        RestoreApplicationPageShell();
        if (VisualTheme != AppVisualTheme.Minimal)
        {
            SyncAutoExtractVisualLayout();
            SyncProcessingRecordsVisualLayout();
        }
        for(var i=_layoutRestore.Count-1;i>=0;i--)_layoutRestore[i]();
        _layoutRestore.Clear();
        if(VisualTheme==AppVisualTheme.Screen)ApplyScreenLayout();
        if(VisualTheme==AppVisualTheme.Purple)ApplyPurpleLayout();
        if(VisualTheme==AppVisualTheme.Space)ApplySpaceLayout();

        if(IsOrbitalSceneTheme)ApplyOrbitalLayout();

        // 排序只是为了让"谁的规则后写"一眼可见，不依赖调用顺序产生效果。
        if (!Localization.IsChinese)
        {
            if (VisualTheme == AppVisualTheme.Editorial)
            {
                Remember(EditorialShell.ColumnDefinitions[0], ColumnDefinition.WidthProperty).Set(ColumnDefinition.WidthProperty, new GridLength(100));
                foreach (var button in new ButtonBase[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab, ProcessingRecordsButton, AppearanceButton, SettingsAboutButton })
                    LayoutNavButton(button, double.NaN, 54, 10);
            }
            if (VisualTheme == AppVisualTheme.Screen) LayoutNavButton(AppearanceButton, 92, 40, 12);
        }
        foreach (var button in new Button[] { ProcessingRecordsButton, AppearanceButton, SettingsAboutButton })
            Remember(button, Control.TemplateProperty, Control.ForegroundProperty)
                .Set(Control.TemplateProperty, (ControlTemplate)FindResource("GlassRailTemplate"))
                .Set(Control.ForegroundProperty, FindResource("WorkspaceRailInkBrush"));
        if(VisualTheme==AppVisualTheme.Minimal)ApplyMinimalLayout();

        // 4.0 两套工作室主题：Paper 纸张工作室 / Desk 桌面文件场景。
        // 刻意排在最后 —— 它们有**自己的**独立版式与宿主网格（见 MainWindow.StudioThemes.cs），
        if (IsStudioTheme) ApplyStudioLayout();
        if (VisualTheme == AppVisualTheme.Minimal)
        {
            SyncProcessingRecordsVisualLayout();
            SyncAutoExtractVisualLayout();
        }
        SyncApplicationPageShell();
        SyncFeatureNavigation();
        InvalidateMeasure();
    }
    private DependencyPropertySnapshot Remember(DependencyObject target,params DependencyProperty[] properties)
    {
        var snapshot=new DependencyPropertySnapshot(target,properties);_layoutRestore.Add(snapshot.Restore);return snapshot;
    }
    private void ApplyScreenLayout()
    {
        var row=new RowDefinition{Height=new GridLength(48)};
        EditorialShell.RowDefinitions.Insert(1,row);_layoutRestore.Add(()=>EditorialShell.RowDefinitions.Remove(row));
        Remember(EditorialShell.ColumnDefinitions[0],ColumnDefinition.WidthProperty).Set(ColumnDefinition.WidthProperty,new GridLength(0));
        Remember(EditorialRail,Grid.ColumnSpanProperty,Border.BorderThicknessProperty).Set(Grid.ColumnSpanProperty,2).Set(Border.BorderThicknessProperty,new Thickness(0,0,0,1));
        Remember(MainGrid,Grid.ColumnProperty,Grid.ColumnSpanProperty,Grid.RowProperty,MarginProperty).Set(Grid.ColumnProperty,0).Set(Grid.ColumnSpanProperty,2).Set(Grid.RowProperty,2).Set(MarginProperty,new Thickness(24,16,24,10));
        Remember(EditorialRailDock,DockPanel.LastChildFillProperty,MarginProperty).Set(DockPanel.LastChildFillProperty,false).Set(MarginProperty,new Thickness(10,4,10,4));
        Remember(EditorialRailModes,StackPanel.OrientationProperty,DockPanel.DockProperty,MarginProperty).Set(StackPanel.OrientationProperty,Orientation.Horizontal).Set(DockPanel.DockProperty,Dock.Left).Set(MarginProperty,new Thickness(0));
        Remember(EditorialRailBottom,StackPanel.OrientationProperty,DockPanel.DockProperty,MarginProperty).Set(StackPanel.OrientationProperty,Orientation.Horizontal).Set(DockPanel.DockProperty,Dock.Right).Set(MarginProperty,new Thickness(0));
        foreach(var text in EditorialRailBottom.Children.OfType<TextBlock>())Remember(text,VisibilityProperty).Set(VisibilityProperty,Visibility.Collapsed);
        foreach(var tab in new[]{ExtractModeTab,CreateModeTab,ConvertModeTab,ImageModeTab})LayoutNavButton(tab,105,40,12);
        LayoutNavButton(ProcessingRecordsButton,84,40,11);LayoutNavButton(AppearanceButton,72,40,12);LayoutNavButton(SettingsAboutButton,102,40,11);
        foreach(var column in EditorialHero.ColumnDefinitions)Remember(column,ColumnDefinition.WidthProperty).Set(ColumnDefinition.WidthProperty,new GridLength(1,GridUnitType.Star));
    }
    private void ApplyPurpleLayout()
    {
        var compact=!IsWideWorkspace;
        Remember(EditorialShell.ColumnDefinitions[0],ColumnDefinition.WidthProperty).Set(ColumnDefinition.WidthProperty,new GridLength(compact?92:170));
        Remember(MainGrid,MarginProperty).Set(MarginProperty,new Thickness(18,18,18,10));
        _railHeaderModes??=GroupHeading("文件处理");_railHeaderEntries??=GroupHeading("常用入口");
        EditorialRailModes.Children.Insert(0,_railHeaderModes);
        EditorialRailModes.Children.Insert(EditorialRailModes.Children.IndexOf(ProcessingRecordsButton),_railHeaderEntries);
        _layoutRestore.Add(()=>{EditorialRailModes.Children.Remove(_railHeaderModes);EditorialRailModes.Children.Remove(_railHeaderEntries);});
        foreach(var heading in new[]{_railHeaderModes,_railHeaderEntries})heading.SetResourceReference(TextBlock.TextProperty,heading.Tag);
        foreach(var tab in new[]{ExtractModeTab,CreateModeTab,ConvertModeTab,ImageModeTab})LayoutNavButton(tab,double.NaN,40,compact?10:12,compact?46:100);
        LayoutNavButton(ProcessingRecordsButton,double.NaN,38,compact?10:12,compact?46:100);
        LayoutNavButton(AppearanceButton,double.NaN,38,11,compact?46:100);LayoutNavButton(SettingsAboutButton,double.NaN,38,compact?10:11,compact?46:100);
        foreach(var text in EditorialRailBottom.Children.OfType<TextBlock>())Remember(text,VisibilityProperty).Set(VisibilityProperty,Visibility.Collapsed);
        if (compact)
        {
            if (SettingsAboutButton.Content is StackPanel panel)
                foreach (var label in panel.Children.OfType<TextBlock>())
                    Remember(label, TextBlock.TextProperty).Set(TextBlock.TextProperty, Localization.Get("设置"));
            return;
        }
        var top=new RowDefinition{Height=GridLength.Auto};var bottom=new RowDefinition{Height=GridLength.Auto};
        EditorialHero.RowDefinitions.Add(top);EditorialHero.RowDefinitions.Add(bottom);
        _layoutRestore.Add(()=>{EditorialHero.RowDefinitions.Remove(top);EditorialHero.RowDefinitions.Remove(bottom);});
        Remember(EditorialHero.ColumnDefinitions[0],ColumnDefinition.WidthProperty).Set(ColumnDefinition.WidthProperty,new GridLength(3,GridUnitType.Star));
        Remember(EditorialHero.ColumnDefinitions[1],ColumnDefinition.WidthProperty).Set(ColumnDefinition.WidthProperty,new GridLength(2,GridUnitType.Star));
        Remember(EditorialHero.ColumnDefinitions[2],ColumnDefinition.WidthProperty).Set(ColumnDefinition.WidthProperty,new GridLength(0));
        Remember(EditorialArchiveCard,Grid.RowSpanProperty,MarginProperty).Set(Grid.RowSpanProperty,2).Set(MarginProperty,new Thickness(0,0,12,0));
        Remember(EditorialCheckCard,MarginProperty).Set(MarginProperty,new Thickness(0));
        Remember(EditorialAssistantCard,Grid.RowProperty,Grid.ColumnProperty,MarginProperty).Set(Grid.RowProperty,1).Set(Grid.ColumnProperty,1).Set(MarginProperty,new Thickness(0,8,0,0));
    }
    /// <summary>
    /// 空间工作台：左侧竖栏整条移到底部成为悬浮导航，主内容区改由
    /// <see cref="ApplySpaceSceneLayout"/> 摆成**非对称拼贴**（列宽不等等、卡片高低错位、
    /// 主拖放卡轻微倾斜）。
    ///
    /// 全部改动都经过 <see cref="Remember"/>（Snapshot）登记，切回其它主题时逐项还原，
    /// 不会把上一个主题的行定义 / 朝向 / 宽度 / 变换留在界面上。
    ///
    /// 宽度预算按最小窗口 820 设计（7 个入口合计约 700，条内可用约 760），
    /// 因此 920 宽下同样不会挤在一起或溢出窗口。
    /// </summary>
    private void ApplySpaceLayout()
    {
        var bar=new RowDefinition{Height=GridLength.Auto};
        EditorialShell.RowDefinitions.Add(bar);
        _layoutRestore.Add(()=>EditorialShell.RowDefinitions.Remove(bar));

        // 原来的 78px 竖栏让位给内容：底部导航整条横跨两列
        Remember(EditorialShell.ColumnDefinitions[0],ColumnDefinition.WidthProperty).Set(ColumnDefinition.WidthProperty,new GridLength(0));
        var navMargin=CurrentSpaceSceneTier==SpaceSceneTier.Compact?new Thickness(18,4,18,10):new Thickness(18,6,18,12);
        Remember(EditorialRail,Grid.RowProperty,Grid.ColumnProperty,Grid.ColumnSpanProperty,Border.BorderThicknessProperty,Border.CornerRadiusProperty,MarginProperty,Border.PaddingProperty,HorizontalAlignmentProperty,MaxWidthProperty)
            .Set(Grid.RowProperty,2).Set(Grid.ColumnProperty,0).Set(Grid.ColumnSpanProperty,2)
            .Set(Border.BorderThicknessProperty,new Thickness(0)).Set(Border.CornerRadiusProperty,new CornerRadius(18))
            .Set(MarginProperty,navMargin).Set(Border.PaddingProperty,new Thickness(10,4,10,4))
            .Set(HorizontalAlignmentProperty,HorizontalAlignment.Center).Set(MaxWidthProperty,880d);

        Remember(EditorialRailDock,DockPanel.LastChildFillProperty,MarginProperty)
            .Set(DockPanel.LastChildFillProperty,false).Set(MarginProperty,new Thickness(0));
        Remember(EditorialRailModes,StackPanel.OrientationProperty,DockPanel.DockProperty,MarginProperty,VerticalAlignmentProperty)
            .Set(StackPanel.OrientationProperty,Orientation.Horizontal).Set(DockPanel.DockProperty,Dock.Left)
            .Set(MarginProperty,new Thickness(0)).Set(VerticalAlignmentProperty,VerticalAlignment.Center);
        Remember(EditorialRailBottom,StackPanel.OrientationProperty,DockPanel.DockProperty,MarginProperty,VerticalAlignmentProperty)
            .Set(StackPanel.OrientationProperty,Orientation.Horizontal).Set(DockPanel.DockProperty,Dock.Right)
            .Set(MarginProperty,new Thickness(0)).Set(VerticalAlignmentProperty,VerticalAlignment.Center);
        foreach(var text in EditorialRailBottom.Children.OfType<TextBlock>())Remember(text,VisibilityProperty).Set(VisibilityProperty,Visibility.Collapsed);

        foreach(var tab in new[]{ExtractModeTab,CreateModeTab,ConvertModeTab,ImageModeTab})LayoutNavButton(tab,96,34,12,70);
        LayoutNavButton(ProcessingRecordsButton,100,34,12,74);
        LayoutNavButton(AppearanceButton,82,34,12,56);
        LayoutNavButton(SettingsAboutButton,112,34,12,86);

        // 主内容区：非对称拼贴 + 倾斜 + 叠层。
        //
        // 原先这里把拖放区压回单列、圆角压成 12，并写下「不做任何倾斜 / 变换」；
        // 那条限制正是空间主题看起来只是「换了色的三等分」的原因 ——
        // 现在改为交给 MainWindow.SpaceScene.cs：尺寸、角度、错位都在那里集中定义，
        // 并且同样走 Remember 登记（切走时逐项还原）。
        // 宽屏解压走独立参考场景（真实控件重挂到 1536×880 画布）；
        // 窄窗口 / 忙碌态继续用 3.5 的拼贴布局。
        if (ReferenceSceneActive) ApplyReferenceSceneLayout();
        else ApplySpaceSceneLayout();
    }
    private static TextBlock GroupHeading(string key)
    {
        var heading=new TextBlock{Tag=key,FontSize=10,FontWeight=FontWeights.SemiBold,Margin=new Thickness(8,14,4,8)};
        heading.SetResourceReference(TextBlock.ForegroundProperty,"TextFillColorTertiaryBrush");return heading;
    }
    private void LayoutNavButton(ButtonBase button,double width,double height,double font,double? labelMaxWidth=null)
    {
        var englishVertical = !Localization.IsChinese && double.IsNaN(width)
            && EditorialShell.ColumnDefinitions[0].Width.Value <= 110;
        if (englishVertical) { height = 54; font = 10; }
        else if (!Localization.IsChinese)
        {
            font = Math.Min(font, 11);
            if ((button == CreateModeTab || button == ConvertModeTab) && width >= 90 && width <= 105) width += 8;
        }
        Remember(button,WidthProperty,HeightProperty,MarginProperty,Control.PaddingProperty).Set(WidthProperty,width).Set(HeightProperty,height).Set(MarginProperty,new Thickness(3,1,3,1));
        if (!Localization.IsChinese && !englishVertical) button.Padding = new Thickness(4, 2, 4, 2);
        if(button.Content is not StackPanel panel)return;
        Remember(panel,StackPanel.OrientationProperty).Set(StackPanel.OrientationProperty,englishVertical ? Orientation.Vertical : Orientation.Horizontal);
        var texts=panel.Children.OfType<TextBlock>().ToArray();
        var hasVector = panel.Children.OfType<Controls.TechIcon>().Any();
        foreach (var icon in panel.Children.OfType<Controls.TechIcon>())
            Remember(icon,WidthProperty,HeightProperty,MarginProperty).Set(WidthProperty,20d).Set(HeightProperty,20d).Set(MarginProperty,englishVertical ? new Thickness(0) : new Thickness(0,0,6,0));
        for(var i=0;i<texts.Length;i++)
        {
            Remember(texts[i],TextBlock.FontSizeProperty,WidthProperty,MaxWidthProperty,MarginProperty,TextBlock.TextWrappingProperty,TextBlock.TextTrimmingProperty)
                .Set(TextBlock.FontSizeProperty,i==0&&!hasVector?16d:font).Set(WidthProperty,double.NaN).Set(MaxWidthProperty,englishVertical ? Math.Max(56,EditorialShell.ColumnDefinitions[0].Width.Value-12) : i==0&&!hasVector?double.PositiveInfinity:labelMaxWidth??width-28)
                .Set(MarginProperty,i==0&&!hasVector?new Thickness(0,0,6,0):new Thickness(0)).Set(TextBlock.TextWrappingProperty,TextWrapping.NoWrap).Set(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        }
    }
}
