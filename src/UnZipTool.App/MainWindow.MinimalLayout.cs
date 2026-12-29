using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace UnZipTool.App;

public partial class MainWindow
{
    private const double MinimalCardRadius = 0;
    private const double MinimalRailWidthWide = 96;
    private const double MinimalRailWidthNarrow = 96;
    private const double MinimalButtonHeight = 44;
    private const double MinimalPrimaryHeight = 46;
    internal bool MinimalLayoutActive => VisualTheme == AppVisualTheme.Minimal;
    private bool MinimalWideTier => IsWideWorkspace;

    private void LayoutMinimalNavItem(Control item, bool wide)
    {
        Remember(item, HeightProperty, MinHeightProperty, WidthProperty, MarginProperty,
                Control.PaddingProperty, Control.HorizontalContentAlignmentProperty)
            .Set(HeightProperty, 56d).Set(MinHeightProperty, 56d).Set(WidthProperty, double.NaN)
            .Set(MarginProperty, new Thickness(6, 2, 6, 2)).Set(Control.PaddingProperty, new Thickness(2, 0, 2, 0))
            .Set(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center);
    }

    private IEnumerable<Border> MainGridSurfaceCards()
    {
        yield return EditorialArchiveCard; yield return EditorialCheckCard;
        yield return EditorialAssistantCard; yield return ArchiveContentCard;
    }

    private void ApplyMinimalSpacing(bool wide)
    {
        Remember(MainGrid, MarginProperty, MaxWidthProperty, HorizontalAlignmentProperty)
            .Set(MarginProperty, wide ? new Thickness(40, 12, 20, 12) : new Thickness(20, 8, 20, 12))
            .Set(MaxWidthProperty, 1100d).Set(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        Remember(MainGrid.ColumnDefinitions[1], ColumnDefinition.WidthProperty)
            .Set(ColumnDefinition.WidthProperty, new GridLength(0));
        Remember(EditorialOutputPane, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        Remember(ContentRow, RowDefinition.HeightProperty, RowDefinition.MinHeightProperty)
            .Set(RowDefinition.HeightProperty, _viewModel.IsExtractMode ? new GridLength(1, GridUnitType.Star) : new GridLength(0))
            .Set(RowDefinition.MinHeightProperty, 0d);
        foreach (var row in new[] { 6, 7, 8, 9 })
        {
            var active = row == 6 && _viewModel.IsCreateMode || row == 7 && _viewModel.IsConvertMode || row == 8 && _viewModel.IsImageMode;
            Remember(MainGrid.RowDefinitions[row], RowDefinition.HeightProperty)
                .Set(RowDefinition.HeightProperty, active ? new GridLength(1, GridUnitType.Star) : new GridLength(0));
        }
        foreach (var surface in MainGrid.Children.OfType<Border>().Where(b => Grid.GetRow(b) is 5 or 6 or 7 or 8))
        {
            Remember(surface, Border.BorderThicknessProperty, Border.CornerRadiusProperty, Border.PaddingProperty,
                    EffectProperty, Border.BackgroundProperty)
                .Set(Border.BorderThicknessProperty, new Thickness(0)).Set(Border.CornerRadiusProperty, new CornerRadius(0))
                .Set(Border.PaddingProperty, new Thickness(0, 6, 0, 6)).Set(EffectProperty, null)
                .Set(Border.BackgroundProperty, ResourceBrush("ApplicationPageBackgroundThemeBrush"));
            if (Grid.GetRow(surface) is 6 or 7 or 8 && surface.Child is Grid form)
            {
                var fileRow = Grid.GetRow(surface) == 6 ? 1 : 2;
                Remember(form.RowDefinitions[fileRow], RowDefinition.HeightProperty)
                    .Set(RowDefinition.HeightProperty, new GridLength(1, GridUnitType.Star));
                foreach (var list in form.Children.OfType<FrameworkElement>().Where(e => Grid.GetRow(e) == fileRow))
                {
                    Remember(list, MaxHeightProperty).Set(MaxHeightProperty, double.PositiveInfinity);
                    if (list is Grid fileArea)
                        foreach (var empty in fileArea.Children.OfType<Border>())
                            Remember(empty, Border.PaddingProperty, Border.BackgroundProperty, Border.CornerRadiusProperty)
                                .Set(Border.PaddingProperty,new Thickness(12,8,12,8))
                                .Set(Border.BackgroundProperty,ResourceBrush("ApplicationPageBackgroundThemeBrush"))
                                .Set(Border.CornerRadiusProperty,new CornerRadius(0));
                }
                foreach (var info in form.Children.OfType<Border>().Where(b => Grid.GetRow(b) == 0))
                {
                    Remember(info, Border.BackgroundProperty, Border.BorderThicknessProperty, Border.BorderBrushProperty)
                        .Set(Border.BackgroundProperty, ResourceBrush("ApplicationPageBackgroundThemeBrush"))
                        .Set(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1))
                        .Set(Border.BorderBrushProperty, ResourceBrush("DividerStrokeColorDefaultBrush"));
                    foreach (var text in DescendantsOf(info).OfType<TextBlock>().Where(t => t.Foreground != ResourceBrush("DangerBrush")))
                        Remember(text, TextBlock.ForegroundProperty).Set(TextBlock.ForegroundProperty, ResourceBrush("TextFillColorSecondaryBrush"));
                }
            }
        }
        if (MainGrid.Children.OfType<Border>().FirstOrDefault(b => Grid.GetRow(b) == 5)?.Child is Grid outputRow)
        {
            foreach (var item in outputRow.Children.OfType<FrameworkElement>().Where(e => e is TextBox || e is TextBlock && Grid.GetColumn(e) == 0))
                Remember(item, VisibilityProperty).Set(VisibilityProperty, Visibility.Visible);
            foreach (var summary in outputRow.Children.OfType<TextBlock>().Where(t => Grid.GetColumnSpan(t) == 2))
                Remember(summary, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        }
        Remember(EditorialHeader, MarginProperty).Set(MarginProperty, new Thickness(0, 0, 0, 12));
        Remember(ArchiveTitleToolbar, MarginProperty).Set(MarginProperty, new Thickness(12, 6, 12, 4));
        foreach (var search in DescendantsOf(ArchiveTitleToolbar).OfType<TextBox>())
            Remember(search, HeightProperty, MinHeightProperty).Set(HeightProperty, 32d).Set(MinHeightProperty, 32d);
        Remember(ArchiveBrowserToolbar, MarginProperty).Set(MarginProperty, new Thickness(12, 0, 12, 6));
        Remember(EditorialHero, MarginProperty).Set(MarginProperty, new Thickness(0, 0, 0, 16));
    }

    private void ApplyMinimalDropBar(bool wide)
    {
        Remember(DragArea, HeightProperty).Set(HeightProperty, 60d);
        if (DragArea.Child is not Grid drop) return;
        foreach (var child in drop.Children.OfType<FrameworkElement>().Where(c => !ReferenceEquals(c, DragDash)))
            Remember(child, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        var motif = new Controls.BoxDotMotif { Width = 32, Height = 32, IsHitTestVisible = false };
        _minimalMotif = motif;
        var title = new TextBlock { FontSize = 14, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0,4,0,0),
            MaxHeight = 20, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12,0,12,0), IsHitTestVisible = false };
        content.Children.Add(motif); content.Children.Add(title);
        void UpdateGlyph()
        {
            if (_minimalCompletedArchive != _viewModel.ArchiveFilePath || !_viewModel.HasWorkToDo) _minimalCompleted = false;
            var processing = _viewModel.IsBusy && (_viewModel.ExtractHereCommand.IsRunning || _viewModel.ExtractToDesktopCommand.IsRunning);
            var state = _minimalDragging ? "dragging" : processing ? "extracting" : _minimalCompleted && !_viewModel.IsBusy ? "done"
                : _viewModel.ArchiveCheckFailed ? "damaged" : _viewModel.HasEncryptedEntries ? "encrypted" : _viewModel.HasWorkToDo ? "ready" : "empty";
            motif.State = state;
            title.Text = _minimalDragging ? Localization.Get("松手即可载入。")
                : _viewModel.HasWorkToDo ? System.IO.Path.GetFileName(_viewModel.ArchiveFilePath)
                : Localization.Get("拖入压缩包，或点击选择");
        }
        PropertyChangedEventHandler changed = (_, _) => Dispatcher.BeginInvoke(() => { if (MinimalLayoutActive && ReferenceEquals(_minimalMotif,motif)) UpdateGlyph(); });
        _viewModel.PropertyChanged += changed;
        _viewModel.ExtractHereCommand.PropertyChanged += changed;
        _viewModel.ExtractToDesktopCommand.PropertyChanged += changed;
        _updateMinimalGlyph = UpdateGlyph; UpdateGlyph();
        drop.Children.Add(content);
        _referenceUndo.Add(() => {
            _viewModel.PropertyChanged -= changed;
            _viewModel.ExtractHereCommand.PropertyChanged -= changed;
            _viewModel.ExtractToDesktopCommand.PropertyChanged -= changed;
            if (ReferenceEquals(_minimalMotif,motif)) { _minimalMotif = null; _updateMinimalGlyph = null; _minimalDragging = false; }
            drop.Children.Remove(content);
        });
    }

}
