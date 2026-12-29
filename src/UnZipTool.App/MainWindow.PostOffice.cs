using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UnZipTool.App;

public partial class MainWindow
{
    /// <summary>The native counter keeps the same browser, selection and operation controls.</summary>
    private void ApplyPostOfficeLayout(bool narrow)
    {
        ApplyPaperStudioNavigation(narrow);
        var walnut = StudioBrush(StudioRailTabKey);
        var paper = StudioBrush(StudioPaperPanelKey);
        var postalRed = StudioBrush(StudioAccentKey);
        EditorialRail.Background = walnut;
        EditorialRail.Padding = new Thickness(narrow ? 10 : 24, 6, narrow ? 10 : 24, 6);
        foreach (var item in new ButtonBase[] { ExtractModeTab, CreateModeTab, ConvertModeTab,
                     ImageModeTab, ProcessingRecordsButton, AppearanceButton, SettingsAboutButton })
        {
            // ApplyPaperStudioNavigation has already recorded the original templates for restoration.
            item.Template = (ControlTemplate)FindResource(item is RadioButton
                ? "PostOfficeNavTemplate" : "PostOfficeRailTemplate");
            item.Margin = new Thickness(2, 0, 2, 0);
            item.Height = 40;
        }

        if (EditorialHeader.Children.OfType<StackPanel>().FirstOrDefault() is { } headings)
        {
            var caption = headings.Children.OfType<TextBlock>().First();
            Remember(caption, TextBlock.TextProperty, TextBlock.ForegroundProperty, TextBlock.FontWeightProperty)
                .Set(TextBlock.TextProperty, "FILEBOX   /   POST OFFICE")
                .Set(TextBlock.ForegroundProperty, postalRed)
                .Set(TextBlock.FontWeightProperty, FontWeights.Bold);
        }
        var stamp = new Grid
        {
            Width = 100, Height = 45, Margin = new Thickness(0, 0, 14, 0),
            IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right
        };
        stamp.Children.Add(new Path
        {
            Stroke = postalRed, StrokeThickness = 1.3,
            Data = Geometry.Parse("M1,14 C18,6 32,20 48,12 M1,22 C18,14 32,28 48,20 M1,30 C18,22 32,36 48,28")
        });
        var seal = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Right, Width = 44, Height = 44,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(-12)
        };
        foreach (var inset in new[] { 1d, 4d })
            seal.Children.Add(new Ellipse { Margin = new Thickness(inset), Stroke = postalRed });
        seal.Children.Add(new TextBlock
        {
            Text = "FB", FontFamily = new FontFamily("Georgia"), FontWeight = FontWeights.Bold,
            FontSize = 16, Foreground = postalRed,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        stamp.Children.Add(seal);
        DockPanel.SetDock(stamp, Dock.Right);
        EditorialHeader.Children.Add(stamp);
        _referenceUndo.Add(() => EditorialHeader.Children.Remove(stamp));

        Remember(EditorialHero, Panel.BackgroundProperty).Set(Panel.BackgroundProperty, walnut);
        foreach (var item in new[] { EditorialArchiveCard, EditorialCheckCard, EditorialAssistantCard })
        {
            Remember(item, Border.CornerRadiusProperty, MarginProperty, Border.BorderThicknessProperty,
                    Border.BorderBrushProperty, Border.BackgroundProperty)
                .Set(Border.CornerRadiusProperty, new CornerRadius(2))
                .Set(MarginProperty, new Thickness(4))
                .Set(Border.BorderThicknessProperty, new Thickness(1))
                .Set(Border.BorderBrushProperty, StudioBrush(StudioPaperLineKey))
                .Set(Border.BackgroundProperty, paper);
        }
    }
}
