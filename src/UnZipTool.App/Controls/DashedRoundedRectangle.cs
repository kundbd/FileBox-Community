using System;
using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App.Controls;

/// <summary>
/// 按本次排列后的 RenderSize 绘制圆角虚线。
/// 描边不参与测量，避免窗口缩小时使用上一次尺寸的几何轮廓。
/// </summary>
public sealed class DashedRoundedRectangle : FrameworkElement
{
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(DashedRoundedRectangle),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(DashedRoundedRectangle),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender),
        value => value is double thickness && double.IsFinite(thickness) && thickness >= 0);
    public static readonly DependencyProperty StrokeDashArrayProperty = DependencyProperty.Register(
        nameof(StrokeDashArray), typeof(DoubleCollection), typeof(DashedRoundedRectangle),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public DoubleCollection? StrokeDashArray { get => (DoubleCollection?)GetValue(StrokeDashArrayProperty); set => SetValue(StrokeDashArrayProperty, value); }
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(
            nameof(CornerRadius),
            typeof(double),
            typeof(DashedRoundedRectangle),
            new FrameworkPropertyMetadata(
                0.0,
                FrameworkPropertyMetadataOptions.AffectsRender),
            value => value is double radius && double.IsFinite(radius) && radius >= 0);

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
            base.OnRender(drawingContext);
            var width = RenderSize.Width;
            var height = RenderSize.Height;
            if (Stroke is null || StrokeThickness <= 0 || !double.IsFinite(width) || !double.IsFinite(height)) return;

            // 描边以路径为中心线，向内收半个线宽，避免被容器裁掉
            var padding = StrokeThickness / 2;
            var right = width - padding;
            var bottom = height - padding;

            if (right <= padding || bottom <= padding)
            {
                return;
            }

            // 圆角半径不得超过短边一半
            var radius = Math.Max(0, Math.Min(CornerRadius, Math.Min(right - padding, bottom - padding) / 2));

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var start = new Point(padding + radius, padding);
                ctx.BeginFigure(start, isFilled: false, isClosed: true);

                // 上 → 右 → 下 → 左，每段直线后接一个 90° 圆角
                ctx.LineTo(new Point(right - radius, padding), true, false);
                ctx.ArcTo(new Point(right, padding + radius),
                    new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);

                ctx.LineTo(new Point(right, bottom - radius), true, false);
                ctx.ArcTo(new Point(right - radius, bottom),
                    new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);

                ctx.LineTo(new Point(padding + radius, bottom), true, false);
                ctx.ArcTo(new Point(padding, bottom - radius),
                    new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);

                ctx.LineTo(new Point(padding, padding + radius), true, false);
                ctx.ArcTo(start,
                    new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
            }

            geometry.Freeze();
            var pen = new Pen(Stroke, StrokeThickness);
            if (StrokeDashArray is { Count: > 0 }) pen.DashStyle = new DashStyle(StrokeDashArray, 0);
            drawingContext.DrawGeometry(null, pen, geometry);
    }
}
