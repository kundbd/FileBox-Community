using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UnZipTool.App;

public partial class MainWindow
{
    private Grid? _spacePortal;
    private UIElement? _spaceArchiveContent;
    private int _spaceDragIndex;

    // The drop target remains the original control, with its original events and bindings.
    // Only its parent changes. Restore this before restoring the saved layout properties.
    private void ApplySpacePortal()
    {
        if (!IsWideWorkspace || !_viewModel.IsExtractMode || _viewModel.IsBusy) return;
        _spaceArchiveContent = EditorialArchiveCard.Child;
        if (_spaceArchiveContent is null) return;
        _spaceDragIndex = MainGrid.Children.IndexOf(DragArea);
        MainGrid.Children.Remove(DragArea);
        EditorialArchiveCard.Child = null;

        _spacePortal = new Grid();
        _spacePortal.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _spacePortal.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Remember(DragArea, Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty,
                HeightProperty, MarginProperty, RenderTransformProperty)
            .Set(Grid.RowProperty, 0).Set(Grid.ColumnProperty, 0).Set(Grid.ColumnSpanProperty, 1)
            .Set(HeightProperty, 182d).Set(MarginProperty, new Thickness(0, 10, 0, 12))
            .Set(RenderTransformProperty, Tilt(-0.4));
        Remember(_spaceArchiveContent, Grid.RowProperty).Set(Grid.RowProperty, 1);
        _spacePortal.Children.Add(DragArea);
        _spacePortal.Children.Add(_spaceArchiveContent);
        EditorialArchiveCard.Child = _spacePortal;

        if (_spaceArchiveContent is Grid summary)
        {
            Remember(summary.ColumnDefinitions[1], ColumnDefinition.WidthProperty)
                .Set(ColumnDefinition.WidthProperty, new GridLength(0));
            Remember(ArchiveThemeGraphic, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
            foreach (var heading in summary.Children.OfType<TextBlock>().Where(t => Grid.GetRow(t) == 0))
                Remember(heading, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        }

        ApplySpaceCard(EditorialArchiveCard, new Thickness(22, 20, 24, 14), -3.2);
        Remember(DragArea, Border.BackgroundProperty);
        DragArea.SetResourceReference(Border.BackgroundProperty, "WorkspaceArchiveBrush");
        Remember(EditorialCheckCard, HeightProperty, VerticalAlignmentProperty)
            .Set(HeightProperty, 210d).Set(VerticalAlignmentProperty, VerticalAlignment.Top);
        Remember(EditorialAssistantCard, HeightProperty, VerticalAlignmentProperty)
            .Set(HeightProperty, 224d).Set(VerticalAlignmentProperty, VerticalAlignment.Top);
        Remember(EditorialHero, MarginProperty).Set(MarginProperty, new Thickness(4, 6, 8, 16));

        if (DragArea.Child is Grid drop)
        {
            var choose = new Button
            {
                Content = Localization.Get("选择文件"), Width = 184, Height = 38,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 14),
            };
            choose.SetResourceReference(StyleProperty, "PrimaryButton");
            choose.Click += (sender, e) => { e.Handled = true; BrowseArchiveButton_Click(sender, e); };
            drop.Children.Add(choose);
            _layoutRestore.Add(() => drop.Children.Remove(choose));
        }
    }

    private void RestoreSpacePortal()
    {
        if (_spacePortal is null) return;
        _spacePortal.Children.Remove(DragArea);
        if (_spaceArchiveContent is not null) _spacePortal.Children.Remove(_spaceArchiveContent);
        EditorialArchiveCard.Child = _spaceArchiveContent;
        MainGrid.Children.Insert(Math.Clamp(_spaceDragIndex, 0, MainGrid.Children.Count), DragArea);
        _spacePortal = null;
        _spaceArchiveContent = null;
    }

    private void ArrangeSpacePortalDecor()
    {
        if (_spacePortal is null) return;
        foreach (var decor in _spaceDecor.Where(d => ReferenceEquals(d.Host, MainGrid) && Grid.GetRow(d.Element) == 3))
        {
            var element = decor.Element;
            Remember(element, Grid.RowProperty, Grid.ColumnProperty, WidthProperty, HeightProperty, MarginProperty,
                    HorizontalAlignmentProperty, Panel.ZIndexProperty)
                .Set(Grid.RowProperty, 2).Set(Grid.ColumnProperty, 0)
                .Set(HorizontalAlignmentProperty, HorizontalAlignment.Left);
            if (element is Canvas)
            {
                Remember(element, MarginProperty, Panel.ZIndexProperty)
                    .Set(MarginProperty, new Thickness(210, -18, 0, 0)).Set(Panel.ZIndexProperty, 2);
            }
            else
            {
                element.Width = 456;
                element.Margin = new Thickness(38, 62, 0, 0);
                if (element is Border sheet) sheet.Height = 264;
            }
        }
    }
}
