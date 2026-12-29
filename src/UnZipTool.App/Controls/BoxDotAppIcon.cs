using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App.Controls;

/// <summary>
/// 清简主题应用盒子图标静态工厂。
/// 产生冻结 DrawingImage：白色 24x24 圆角底、1px 黑框、黑色 cube 立方盒子线条矢量图标（非蓝非红）。
/// 供 MainWindow 标题栏左上图标及 AboutWindow 标题左侧图标复用。
/// </summary>
public static class BoxDotAppIcon
{
    private static DrawingImage? _cachedIcon;
    private static readonly object _syncRoot = new();

    public static DrawingImage Create() => GetOrCreate();

    public static DrawingImage GetOrCreate()
    {
        if (_cachedIcon is not null)
        {
            return _cachedIcon;
        }

        lock (_syncRoot)
        {
            if (_cachedIcon is not null)
            {
                return _cachedIcon;
            }

            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                // 1. 白色 24x24 圆角底，1px 黑框
                var borderPen = new Pen(Brushes.Black, 1.0d);
                borderPen.Freeze();

                var bgBrush = Brushes.White;

                // 24x24 画布：笔触居中 1px，故内缩 0.5px，使其外包围盒精确为 24x24，圆角 4.5px
                dc.DrawRoundedRectangle(bgBrush, borderPen, new Rect(0.5, 0.5, 23.0, 23.0), 4.5, 4.5);

                // 2. 黑色 cube 线条（非蓝非红）
                var cubePen = new Pen(Brushes.Black, 1.3d)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round,
                };
                cubePen.Freeze();

                // 等轴测立方体 9 条可见棱线：
                // 顶面菱形： (12, 6.2) -> (17.2, 9.1) -> (12, 12.0) -> (6.8, 9.1) -> 闭合
                // 外侧立柱与底面边缘： (6.8, 9.1) -> (6.8, 14.9) -> (12, 17.8) -> (17.2, 14.9) -> (17.2, 9.1)
                // 中间垂直棱线： (12, 12.0) -> (12, 17.8)
                var cubeGeometry = Geometry.Parse(
                    "M 12,6.2 L 17.2,9.1 L 12,12 L 6.8,9.1 Z " +
                    "M 6.8,9.1 L 6.8,14.9 L 12,17.8 L 17.2,14.9 L 17.2,9.1 " +
                    "M 12,12 L 12,17.8");
                cubeGeometry.Freeze();

                dc.DrawGeometry(null, cubePen, cubeGeometry);
            }

            group.Freeze();
            var image = new DrawingImage(group);
            image.Freeze();
            _cachedIcon = image;
            return image;
        }
    }
}
