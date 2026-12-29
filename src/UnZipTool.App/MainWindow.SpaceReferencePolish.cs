using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UnZipTool.App;

public partial class MainWindow
{
    private void PolishReferenceScene(Canvas canvas)
    {
        TextOptions.SetTextRenderingMode(canvas,TextRenderingMode.Grayscale);
        RenderOptions.SetClearTypeHint(canvas,ClearTypeHint.Auto);
        PolishReferenceNavigation();
        PolishReferenceFileHeader();
        if (!AppTheme.CurrentIsDark)
        {
            foreach(var (key,color) in new[]{
                ("TextFillColorPrimaryBrush","#152546"),("TextFillColorSecondaryBrush","#5D7195"),
                ("TextFillColorTertiaryBrush","#7485A5"),("TextFillColorDisabledBrush","#93A0B8"),
                ("ControlFillColorDefaultBrush","#EFFFFFFF"),("ControlFillColorSecondaryBrush","#E5F1F6FF"),
                ("ControlStrokeColorDefaultBrush","#B8CBEF"),("DividerStrokeColorDefaultBrush","#C3D4EE"),
                ("WorkspaceCheckInkBrush","#173B44"),("WorkspaceAssistantInkBrush","#563C2C")})
                canvas.Resources[key]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        }

        if (AppTheme.CurrentIsDark)
        {
            GlassCard(EditorialCheckCard, "#F0254852", "#E620334A");
            GlassCard(EditorialAssistantCard, "#F04A3B42", "#E6383449");
            GlassCard(EditorialOutputPane, "#F2213054", "#EB14213D");
            GlassCard(ArchiveContentCard, "#F4223256", "#EC17203E");
        }
        else
        {
            GlassCard(EditorialCheckCard, "#E8C9F9E9", "#D7DCF4FE");
            GlassCard(EditorialAssistantCard, "#EDFDF0DB", "#DEFBEADE");
            GlassCard(EditorialOutputPane, "#EDFFFFFF", "#E3E8F0FF");
            GlassCard(ArchiveContentCard, "#F5FFFFFF", "#EAF0F4FF");
        }

        // Shadow the plate rather than rasterizing the text and inputs with it.
        foreach(var card in new FrameworkElement[]{DragArea,EditorialCheckCard,EditorialAssistantCard,EditorialOutputPane})
        {
            var shadow=new Border{Width=card.Width,Height=card.Height,CornerRadius=new CornerRadius(24),
                Background=Tint(0xFF,0xFF,0xFF,0x38),Effect=GlassSurface(0.16),IsHitTestVisible=false,
                RenderTransform=card.RenderTransform,RenderTransformOrigin=SpacePivot};
            Canvas.SetLeft(shadow,Canvas.GetLeft(card));Canvas.SetTop(shadow,Canvas.GetTop(card));
            canvas.Children.Insert(canvas.Children.IndexOf(card),shadow);
            Remember(card,UIElement.EffectProperty).Set(UIElement.EffectProperty,null);
        }

        foreach(var card in new[]{EditorialCheckCard,EditorialAssistantCard})
        {
            if(card.Child is not Grid grid)continue;
            var header=grid.Children.OfType<StackPanel>().First();
            foreach(var title in header.Children.OfType<TextBlock>().Where(t=>t.Visibility!=Visibility.Collapsed))
                Remember(title,TextBlock.FontSizeProperty).Set(TextBlock.FontSizeProperty,22d);
            foreach(var icon in header.Children.OfType<Border>())
            {
                icon.Width=48;icon.Height=48;icon.CornerRadius=new CornerRadius(24);
                icon.Background=Tint(card==EditorialCheckCard?(byte)0x50:(byte)0xFF,card==EditorialCheckCard?(byte)0xC9:(byte)0xAF,card==EditorialCheckCard?(byte)0x99:(byte)0x54);
                icon.Child=new Path{Data=Geometry.Parse(card==EditorialCheckCard
                    ?"M12,2 L21,6 L20,15 Q18,20 12,23 Q6,20 4,15 L3,6 Z M7,12 L11,16 L17,9"
                    :"M4,20 L15,9 M3,3 L7,7 M17,2 L17,7 M21,10 L17,10 M8,12 L12,16 M14,8 L18,12"),
                    Width=27,Height=27,Stretch=Stretch.Uniform,Stroke=Brushes.White,StrokeThickness=2,
                    StrokeLineJoin=PenLineJoin.Round,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            }
            var bullets=grid.Children.OfType<StackPanel>().Single(p=>Grid.GetRow(p)==1);
            bullets.Margin=new Thickness(0,22,0,8);
            foreach(var line in bullets.Children.OfType<TextBlock>()){line.FontSize=15;line.Margin=new Thickness(0,7,0,7);}
        }

        foreach(var button in new[]{EditorialCheckButton,EditorialAssistantButton})
            Remember(button,HeightProperty,WidthProperty,Control.FontSizeProperty,HorizontalAlignmentProperty,Control.TemplateProperty)
                .Set(HeightProperty,42d).Set(Control.FontSizeProperty,15d)
                .Set(WidthProperty,button==EditorialCheckButton?130d:160d)
                .Set(HorizontalAlignmentProperty,HorizontalAlignment.Right).Set(Control.TemplateProperty,(ControlTemplate)FindResource("GlassSecondaryTemplate"));

        foreach(var button in ReferenceVisuals(DragArea).OfType<Button>().Append(ExtractStartButton))
        {
            Remember(button,Control.TemplateProperty,Control.BackgroundProperty,Control.ForegroundProperty,Control.BorderBrushProperty)
                .Set(Control.TemplateProperty,(ControlTemplate)FindResource("GlassPrimaryTemplate"))
                .Set(Control.BackgroundProperty,new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#6A65FF"),(Color)ColorConverter.ConvertFromString("#3D8DFF"),0))
                .Set(Control.ForegroundProperty,Brushes.White).Set(Control.BorderBrushProperty,Tint(0xFF,0xFF,0xFF,0xA0));
        }

        AddReferenceSketch(canvas,"M178,385 C194,440 228,456 265,459 M249,448 L265,459 L252,471");
    }

    private void PolishReferenceFileHeader()
    {
        var summary=ArchiveTitleToolbar.Children.OfType<StackPanel>().First();
        var heading=summary.Children.OfType<TextBlock>().First();
        Remember(heading,TextBlock.TextProperty,TextBlock.FontSizeProperty);
        heading.FontSize=18;
        BindingOperations.SetBinding(heading,TextBlock.TextProperty,new Binding("ArchiveFilePath")
            {Converter=(IValueConverter)FindResource("ArchiveDisplayName")});
        Remember(ArchiveBrowserToolbar,VisibilityProperty).Set(VisibilityProperty,Visibility.Collapsed);
        var actions=ArchiveTitleToolbar.Children.OfType<StackPanel>().Last();
        var menu=new ContextMenu();
        var tools=new MenuItem{Header=Localization.Get("目录与编辑工具"),IsCheckable=true};
        tools.Click+=(_,_)=>ArchiveBrowserToolbar.Visibility=tools.IsChecked?Visibility.Visible:Visibility.Collapsed;
        menu.Items.Add(tools);
        var browse=new MenuItem{Header=Localization.Get("选择压缩包")+"…"};browse.Click+=BrowseArchiveButton_Click;menu.Items.Add(browse);
        menu.Items.Add(new MenuItem{Header=Localization.Get("清空当前压缩包"),Command=_viewModel.ClearArchivesCommand});
        var button=new Button{Content="⋯",Width=30,Height=30,FontSize=20,MinWidth=0,Padding=new Thickness(0),ContextMenu=menu,ToolTip=Localization.Get("目录、编辑与压缩包操作")};
        button.SetResourceReference(StyleProperty,"SecondaryButton");
        button.Click+=(_,_)=>{menu.PlacementTarget=button;menu.IsOpen=true;};
        actions.Children.Add(button);
        _referenceUndo.Add(()=>actions.Children.Remove(button));
    }

    private void PolishReferenceNavigation()
    {
        if(EditorialHeaderActions.Parent is Panel headerParent)headerParent.Children.Remove(EditorialHeaderActions);
        EditorialCaptionDock.Children.Insert(1,EditorialHeaderActions);
        Remember(EditorialHeaderActions,DockPanel.DockProperty,MarginProperty,WidthProperty,MaxWidthProperty,
                System.Windows.Shell.WindowChrome.IsHitTestVisibleInChromeProperty)
            .Set(DockPanel.DockProperty,Dock.Right).Set(MarginProperty,new Thickness(0,0,14,0))
            .Set(WidthProperty,double.NaN).Set(MaxWidthProperty,520d)
            .Set(System.Windows.Shell.WindowChrome.IsHitTestVisibleInChromeProperty,true);
        Remember(EditorialShell.RowDefinitions[0],RowDefinition.HeightProperty).Set(RowDefinition.HeightProperty,new GridLength(44));
        if(System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
            Remember(chrome,System.Windows.Shell.WindowChrome.CaptionHeightProperty)
                .Set(System.Windows.Shell.WindowChrome.CaptionHeightProperty,44d);
        if(EditorialCaptionDock.Children.OfType<StackPanel>().LastOrDefault() is { } brand)
            foreach(var label in brand.Children.OfType<TextBlock>())
                Remember(label,TextBlock.FontSizeProperty).Set(TextBlock.FontSizeProperty,label.Text.Contains("FILEBOX")?12d:16d);

        foreach(var button in new System.Windows.Controls.Primitives.ButtonBase[]{ExtractModeTab,CreateModeTab,ConvertModeTab,ImageModeTab,ProcessingRecordsButton,AppearanceButton,SettingsAboutButton})
        {
            Remember(button,WidthProperty,HeightProperty).Set(WidthProperty,button==SettingsAboutButton || (!Localization.IsChinese && (button == CreateModeTab || button == ConvertModeTab)) ? 92d:70d).Set(HeightProperty,62d);
            if(button.Content is not StackPanel panel)continue;
            Remember(panel,StackPanel.OrientationProperty).Set(StackPanel.OrientationProperty,Orientation.Vertical);
            foreach(var icon in panel.Children.OfType<Controls.TechIcon>())
                Remember(icon,WidthProperty,HeightProperty,MarginProperty).Set(WidthProperty,24d).Set(HeightProperty,24d).Set(MarginProperty,new Thickness(0,0,0,5));
        }
        Remember(EditorialRail,Border.CornerRadiusProperty).Set(Border.CornerRadiusProperty,new CornerRadius(26));
    }

    private void GlassCard(Border card,string start,string end)
    {
        var brush=new LinearGradientBrush((Color)ColorConverter.ConvertFromString(start),(Color)ColorConverter.ConvertFromString(end),115);brush.Freeze();
        Remember(card,Border.BackgroundProperty,Border.BorderBrushProperty,Border.BorderThicknessProperty,Border.CornerRadiusProperty)
            .Set(Border.BackgroundProperty,brush).Set(Border.BorderBrushProperty,Tint(0xFF,0xFF,0xFF,0xDD))
            .Set(Border.BorderThicknessProperty,new Thickness(1.4)).Set(Border.CornerRadiusProperty,new CornerRadius(24));
    }

    private static IEnumerable<DependencyObject> ReferenceVisuals(DependencyObject parent)
    {
        yield return parent;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            foreach(var node in ReferenceVisuals(VisualTreeHelper.GetChild(parent,i)))yield return node;
    }

    private static void AddReferenceSketch(Canvas canvas,string geometry)
        =>canvas.Children.Add(new Path{Data=Geometry.Parse(geometry),Stroke=Tint(0x67,0x75,0xFF),StrokeThickness=2.6,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,IsHitTestVisible=false});
}
