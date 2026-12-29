using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using UnZipTool.App.Controls;

namespace UnZipTool.App;

public partial class MainWindow
{
    private BoxDotMotif? _minimalMotif;
    private bool _minimalDragging;

    private void ApplyBoxDotIntegration()
    {
        var rail = new Control[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab,
            ProcessingRecordsButton, AppearanceButton, SettingsAboutButton };
        foreach (var button in rail)
        {
            Remember(button, ForegroundProperty).Set(ForegroundProperty, ResourceBrush("TextFillColorSecondaryBrush"));
            foreach (var icon in DescendantsOf(button).OfType<TechIcon>())
            {
                Remember(icon, TechIcon.NavigationProperty, TechIcon.SelectedProperty)
                    .Set(TechIcon.NavigationProperty,true);
                if (button is RadioButton)
                    BindingOperations.SetBinding(icon, TechIcon.SelectedProperty, new Binding("IsChecked") { Source = button });
                System.Windows.Input.MouseEventHandler enter=(_,_)=>icon.AnimateBoxDotProbe(true);
                System.Windows.Input.MouseEventHandler leave=(_,_)=>icon.AnimateBoxDotProbe(false);
                button.MouseEnter+=enter;button.MouseLeave+=leave;
                _referenceUndo.Add(()=>{button.MouseEnter-=enter;button.MouseLeave-=leave;icon.AnimateBoxDotProbe(false);});
            }
        }
        foreach (var (button,kind) in new[] { (ExtractStartButton,"here"), (ExtractDesktopButton,"desktop"),
                    (ExtractSelectedButton,"here"), (BrowseOutputButton,"open") })
            foreach (var icon in DescendantsOf(button).OfType<TechIcon>())
                Remember(icon, TechIcon.KindProperty).Set(TechIcon.KindProperty,kind);

        var primaryStyle = FindResource("BoxDotPrimaryButton");
        foreach (var button in DescendantsOf(MainGrid).OfType<Button>().ToArray())
        {
            // These compact controls have their own sizing; the details style also
            // carries its Content trigger and must not be replaced by a generic style.
            if (ReferenceEquals(button, EditorialCheckDetailsButton) ||
                ReferenceEquals(button, EditorialCheckButton) || ReferenceEquals(button, EditorialAssistantButton)) continue;
            // Existing click handlers, commands, visibility bindings and contents remain intact.
            var isPrimary = ReferenceEquals(button.Style,primaryStyle);
            Remember(button, HeightProperty, MinHeightProperty, Control.PaddingProperty, StyleProperty)
                .Set(HeightProperty,isPrimary?46d:44d).Set(MinHeightProperty,isPrimary?46d:44d)
                .Set(Control.PaddingProperty,new Thickness(12,0,12,0));
            if (!isPrimary) button.Style = (Style)FindResource("BoxDotSecondaryButton");
            var operation = ReferenceEquals(button.Command,_viewModel.CreateArchiveCommand) ? "pack"
                : ReferenceEquals(button.Command,_viewModel.ConvertFilesCommand) ? "docs"
                : ReferenceEquals(button.Command,_viewModel.ConvertImagesCommand) ? "images" : null;
            if (operation is not null)
                foreach (var icon in DescendantsOf(button).OfType<TechIcon>())
                    Remember(icon,TechIcon.KindProperty).Set(TechIcon.KindProperty,operation);
        }

        foreach (var element in DescendantsOf(MainGrid).OfType<ListView>())
            Remember(element, Control.BackgroundProperty, Control.BorderThicknessProperty)
                .Set(Control.BackgroundProperty,ResourceBrush("ApplicationPageBackgroundThemeBrush"))
                .Set(Control.BorderThicknessProperty,new Thickness(0,0,0,1));

        var heading = EditorialHeader.Children.OfType<StackPanel>().FirstOrDefault();
        if (heading is not null)
        {
            foreach (var cap in heading.Children.OfType<TextBlock>().Where(t=>!ReferenceEquals(t,EditorialWorkspaceTitle)))
                Remember(cap,VisibilityProperty).Set(VisibilityProperty,Visibility.Collapsed);
            Remember(EditorialWorkspaceTitle,TextBlock.TextProperty)
                .Set(TextBlock.TextProperty,Localization.Get(_viewModel.IsCreateMode ? "压缩" : _viewModel.IsConvertMode ? "文档"
                    : _viewModel.IsImageMode ? "图片" : "解压"));
            var sentence = new TextBlock { FontSize=14, Margin=new Thickness(0,4,0,0), TextWrapping=TextWrapping.NoWrap,
                TextTrimming=TextTrimming.CharacterEllipsis, MaxWidth=MinimalWideTier?680:380 };
            sentence.SetResourceReference(TextBlock.ForegroundProperty,"TextFillColorSecondaryBrush");
            sentence.SetBinding(TextBlock.TextProperty,new Binding(nameof(_viewModel.StatusText)) { Source=_viewModel });
            sentence.SetBinding(ToolTipProperty,new Binding(nameof(_viewModel.StatusText)) { Source=_viewModel });
            heading.Children.Add(sentence);
            _referenceUndo.Add(()=>heading.Children.Remove(sentence));
        }
        // Short labels in the rail; meaningful action labels elsewhere stay unchanged.
        foreach (var (button,label) in new[] { (ProcessingRecordsButton,Localization.Get("历史")),
                    (AppearanceButton,Localization.Get("主题")), (SettingsAboutButton,Localization.Get("设置")) })
            foreach (var text in DescendantsOf(button).OfType<TextBlock>().Where(t=>t.TemplatedParent is null))
                Remember(text,TextBlock.TextProperty).Set(TextBlock.TextProperty,label);

        var busyCard = MainGrid.Children.OfType<Border>().FirstOrDefault(b=>Grid.GetRow(b)==10);
        if (busyCard is not null)
        {
            Remember(busyCard,Border.PaddingProperty).Set(Border.PaddingProperty,new Thickness(0,12,0,0));
            foreach (var old in DescendantsOf(busyCard).OfType<ProgressBar>())
                Remember(old,VisibilityProperty).Set(VisibilityProperty,Visibility.Collapsed);
            var progress = new BoxDotProgress { Height=9,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false };
            progress.SetBinding(BoxDotProgress.ValueProperty,new Binding(nameof(_viewModel.ProgressValue)) { Source=_viewModel });
            Grid.SetRow(progress,10);Grid.SetColumnSpan(progress,2);Panel.SetZIndex(progress,2);
            void UpdateProgress() => progress.Running = _viewModel.IsBusy && (_viewModel.ExtractHereCommand.IsRunning
                || _viewModel.ExtractToDesktopCommand.IsRunning || _viewModel.CreateArchiveCommand.IsRunning
                || _viewModel.ConvertFilesCommand.IsRunning || _viewModel.ConvertImagesCommand.IsRunning);
            PropertyChangedEventHandler changed = (_,_)=>Dispatcher.BeginInvoke(UpdateProgress);
            _viewModel.PropertyChanged+=changed;
            foreach (var command in new System.ComponentModel.INotifyPropertyChanged[] { _viewModel.ExtractHereCommand,
                         _viewModel.ExtractToDesktopCommand,_viewModel.CreateArchiveCommand,_viewModel.ConvertFilesCommand,_viewModel.ConvertImagesCommand })
                command.PropertyChanged+=changed;
            MainGrid.Children.Add(progress);UpdateProgress();
            _referenceUndo.Add(()=>{
                _viewModel.PropertyChanged-=changed;
                foreach (var command in new System.ComponentModel.INotifyPropertyChanged[] { _viewModel.ExtractHereCommand,
                         _viewModel.ExtractToDesktopCommand,_viewModel.CreateArchiveCommand,_viewModel.ConvertFilesCommand,_viewModel.ConvertImagesCommand })
                    command.PropertyChanged-=changed;
                MainGrid.Children.Remove(progress);
            });
        }
    }
}

internal sealed class BoxDotProgress : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value),typeof(double),typeof(BoxDotProgress),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RunningProperty = DependencyProperty.Register(nameof(Running),typeof(bool),typeof(BoxDotProgress),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Value { get=>(double)GetValue(ValueProperty);set=>SetValue(ValueProperty,value); }
    public bool Running { get=>(bool)GetValue(RunningProperty);set=>SetValue(RunningProperty,value); }
    protected override void OnRender(DrawingContext dc)
    {
        if(!Running||ActualWidth<=0)return;
        var brush=TryFindResource("AccentSolidBrush") as Brush ?? Brushes.Transparent;
        var end=ActualWidth*Math.Clamp(Value,0,100)/100;
        dc.DrawLine(new Pen(brush,2),new Point(0,4.5),new Point(end,4.5));
        dc.DrawEllipse(brush,null,new Point(Math.Clamp(end,4.5,Math.Max(4.5,ActualWidth-4.5)),4.5),4.5,4.5);
    }
}
