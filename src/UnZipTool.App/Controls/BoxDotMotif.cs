using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App.Controls;

public sealed class BoxDotMotif : FrameworkElement
{
    public static readonly DependencyProperty StateProperty=DependencyProperty.Register(nameof(State),typeof(string),typeof(BoxDotMotif),new FrameworkPropertyMetadata("empty",FrameworkPropertyMetadataOptions.AffectsRender,StateChanged));
    public string State { get=>(string)GetValue(StateProperty);set=>SetValue(StateProperty,value); }
    private static readonly DependencyProperty DotPointProperty=DependencyProperty.Register("DotPoint",typeof(Point),typeof(BoxDotMotif),new FrameworkPropertyMetadata(new Point(18,6),FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Geometry Box=Path("M4 11L7.5 6H14 M4 11V18Q4 20 6 20H18Q20 20 20 18V11 M4 11H8L10 14H14L16 11H20");
    private static readonly Geometry Lock=Path("M9 7H15V11H9Z M10.5 7V5A1.5 1.5 0 0 1 13.5 5V7");
    private static readonly Geometry Crack=Path("M13 3L10 8L14 9L12 13");
    private static readonly Geometry Tick=Path("M8 8L11 11L17 3");
    private readonly Stopwatch _time=new();
    private bool _attached;
    public BoxDotMotif(){Loaded+=(_,_)=>Restart();Unloaded+=(_,_)=>Stop();}
    private static Geometry Path(string data){var shape=Geometry.Parse(data);shape.Freeze();return shape;}
    private static void StateChanged(DependencyObject owner,DependencyPropertyChangedEventArgs args)=>((BoxDotMotif)owner).Restart();
    private void Restart(){Stop();_time.Restart();var point=State is "ready" or "dragging"?new Point(12,9):new Point(18,6);
        if(IsLoaded&&SystemParameters.ClientAreaAnimation)BeginAnimation(DotPointProperty,new System.Windows.Media.Animation.PointAnimation(point,TimeSpan.FromMilliseconds(500)){EasingFunction=new System.Windows.Media.Animation.CubicEase{EasingMode=System.Windows.Media.Animation.EasingMode.EaseOut}});
        else {BeginAnimation(DotPointProperty,null);SetValue(DotPointProperty,point);}
        if(IsLoaded&&SystemParameters.ClientAreaAnimation&&State is "extracting" or "done"){CompositionTarget.Rendering+=Frame;_attached=true;}InvalidateVisual();}
    private void Stop(){if(_attached){CompositionTarget.Rendering-=Frame;_attached=false;}_time.Stop();}
    private void Frame(object? sender,EventArgs args){InvalidateVisual();if(State=="done"&&_time.Elapsed.TotalMilliseconds>=600)Stop();}
    private Brush Ink(string key)=>TryFindResource(key) as Brush??Brushes.Black;
    protected override void OnRender(DrawingContext dc)
    {
        if(ActualWidth<=0||ActualHeight<=0)return;
        var scale=Math.Min(ActualWidth,ActualHeight)/24;
        dc.PushTransform(new TranslateTransform((ActualWidth-24*scale)/2,(ActualHeight-24*scale)/2));dc.PushTransform(new ScaleTransform(scale,scale));
        var ink=Ink("TextFillColorPrimaryBrush");var accent=Ink("AccentSolidBrush");var ok=Ink("SuccessBrush");var error=Ink("DangerBrush");
        dc.DrawGeometry(null,BoxDotArtwork.Stroke(ink,1.25),Box);
        switch(State)
        {
            case "encrypted":dc.DrawGeometry(null,BoxDotArtwork.Stroke(ink,1.25),Lock);break;
            case "damaged":dc.DrawEllipse(error,null,new Point(18,6),1.7,1.7);dc.DrawGeometry(null,BoxDotArtwork.Stroke(error,1.5),Crack);break;
            case "extracting":
                if(!SystemParameters.ClientAreaAnimation){dc.DrawEllipse(accent,null,new Point(18,6),1.5,1.5);break;}
                for(var index=0;index<3;index++)
                {
                    var elapsed=_time.Elapsed.TotalMilliseconds-index*250;if(elapsed<0)continue;
                    var phase=(elapsed%1200)/1200;var eased=1-Math.Pow(1-phase,3);
                    dc.PushOpacity(phase<.25?phase/.25:(1-phase)/.75);
                    var radius=1.5*(.6+.4*eased);
                    dc.DrawEllipse(accent,null,new Point(12+8*eased,9-7*eased),radius,radius);dc.Pop();
                }break;
            case "done":
                var progress=SystemParameters.ClientAreaAnimation?Math.Clamp((_time.Elapsed.TotalMilliseconds-100)/500,0,1):1;
                if(progress<1)dc.PushClip(new RectangleGeometry(new Rect(6,1,13*progress,13)));
                dc.DrawGeometry(null,BoxDotArtwork.Stroke(ok,1.8),Tick);if(progress<1)dc.Pop();break;
            default:
                var inside=State is "ready" or "dragging";
                dc.DrawEllipse(State=="dragging"?accent:inside?ink:Ink("TextFillColorSecondaryBrush"),null,(Point)GetValue(DotPointProperty),1.7,1.7);break;
        }
        dc.Pop();dc.Pop();
    }
}
