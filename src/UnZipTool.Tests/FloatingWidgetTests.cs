using System.Windows;
using UnZipTool.App;
using UnZipTool.App.Background;

namespace UnZipTool.Tests;

public sealed class FloatingWidgetTests
{
    [Theory]
    [InlineData(-1910, -190, -1920, -200)]
    [InlineData(-300, 565, -288, 576)]
    [InlineData(-1500, 30, -1500, 30)]
    public void SnappingSupportsNegativeMonitorCoordinates(double x, double y, double expectedX, double expectedY)
    {
        Assert.Equal(new Point(expectedX, expectedY), FloatingWidgetPlacement.Snap(new Point(x, y),
            new Size(288, 304), new Rect(-1920, -200, 1920, 1080)));
    }
    [Fact]
    public void OldSettingsDefaultToHiddenWithNoPosition()
    {
        var settings = AppSettings.Deserialize("{\"AnimateDynamicBackground\":false}");
        Assert.False(settings.ShowFloatingWidget);
        Assert.Null(settings.FloatingWidgetLeft);
        Assert.Null(settings.FloatingWidgetTop);
        Assert.False(settings.AnimateDynamicBackground);
    }

    [Fact]
    public void FloatingSettingsRoundTripDoesNotChangeCloseBehavior()
    {
        var value = AppSettings.Deserialize(AppSettings.Serialize(new AppSettings
        {
            ShowFloatingWidget = true, FloatingWidgetLeft = -1000, FloatingWidgetTop = 42,
            CloseBehavior = CloseBehavior.ExitDirectly, AnimateDynamicBackground = false
        }));
        Assert.True(value.ShowFloatingWidget);
        Assert.Equal(-1000d, value.FloatingWidgetLeft);
        Assert.Equal(42d, value.FloatingWidgetTop);
        Assert.Equal(CloseBehavior.ExitDirectly, value.CloseBehavior);
        Assert.False(value.AnimateDynamicBackground);
    }

    [Theory]
    [InlineData(-10000, -10000, -1920, -200)]
    [InlineData(10000, 10000, -288, 576)]
    [InlineData(-1500, 30, -1500, 30)]
    public void PanelIsClampedToNegativeCoordinateMonitor(double x, double y, double expectedX, double expectedY)
    {
        var point = FloatingWidgetPlacement.Clamp(x, y, new Size(288, 304), new Rect(-1920, -200, 1920, 1080));
        Assert.Equal(new Point(expectedX, expectedY), point);
    }

    [Fact]
    public void InvalidPositionUsesSafeDefault()
    {
        var result = FloatingWidgetPlacement.Clamp(double.NaN, double.PositiveInfinity,
            new Size(148, 84), new Rect(0, 0, 1280, 720));
        Assert.Equal(new Point(1108, 612), result);
    }

    [Fact]
    public void SmallScreenDoesNotThrowOrLoseTopLeft()
    {
        Assert.Equal(new Point(-50, 10), FloatingWidgetPlacement.Clamp(10000, 10000,
            new Size(288, 304), new Rect(-50, 10, 200, 200)));
    }

    [Fact]
    public void OnlyFileToolsAcceptDrops()
    {
        foreach (var tool in Enum.GetValues<FloatingTool>())
            Assert.Equal(tool is not FloatingTool.Help, FloatingWidgetPlacement.AcceptsFiles(tool));
    }

    // ─────────────────────────────────────────────────────────────────
    // 胶囊吸附：坐标一律是"胶囊"（用户看到的那个圆角条）左上角，不是窗口左上角。
    // 阈值 32 DIP；透明边距可以越出屏幕，胶囊必须可见。
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void NegativeCoordinateMonitorSnapMatrix()
    {
        // 副屏在负坐标（左/上）时同一套胶囊吸附规则必须成立。
        // 注意尺寸是**胶囊** 120×56，不是展开窗口 —— 旧版按整个展开窗口算，贴边会差一截。
        var area = new Rect(-1920, -200, 1920, 1080);
        var size = new Size(120, 56);
        var cases = new[]
        {
            (Input: new Point(-1910, -190), Expected: new Point(-1920, -200)),   // 左/上边缘外一点 → 吸附
            (Input: new Point(-140, 565), Expected: new Point(-120, 565)),       // 距右边缘 20 → 吸附，纵向不动
            (Input: new Point(-80, 565), Expected: new Point(-120, 565)),        // 已越界 → 收进右边缘
            (Input: new Point(-1500, 30), Expected: new Point(-1500, 30))        // 屏幕中间 → 不动
        };
        foreach (var (input, expected) in cases)
            Assert.Equal(expected, FloatingWidgetPlacement.Snap(input, size, area));
    }

    [Fact]
    public void CapsuleSnapsWithin32DipsButNotAt33()
    {
        var area = new Rect(0, 0, 1920, 1080);
        var size = new Size(120, 56);
        var right = 1800d;   // 1920 - 120
        var bottom = 1024d;  // 1080 - 56

        // 恰好 32 → 吸附；33 → 保持原位（旧阈值 16 在 32 处不会吸附，这条断言就是回归护栏）
        Assert.Equal(right, FloatingWidgetPlacement.Snap(new Point(right - 32, 500), size, area).X);
        Assert.Equal(right - 33, FloatingWidgetPlacement.Snap(new Point(right - 33, 500), size, area).X);
        Assert.Equal(0, FloatingWidgetPlacement.Snap(new Point(32, 500), size, area).X);
        Assert.Equal(33, FloatingWidgetPlacement.Snap(new Point(33, 500), size, area).X);
        Assert.Equal(bottom, FloatingWidgetPlacement.Snap(new Point(500, bottom - 32), size, area).Y);
        Assert.Equal(500, FloatingWidgetPlacement.Snap(new Point(500, 500), size, area).Y);
    }

    [Fact]
    public void SnappedCapsuleStaysVisibleWhileTransparentMarginMayOverflow()
    {
        var area = new Rect(0, 0, 1920, 1080);
        var capsule = FloatingWidgetPlacement.Snap(new Point(1900, 1060), new Size(120, 56), area);
        Assert.Equal(new Point(1800, 1024), capsule);
        Assert.True(capsule.X + 120 <= area.Right && capsule.Y + 56 <= area.Bottom);

        // 窗口 = 胶囊 - 透明边距：右边/下边会越界 14 DIP，但越界的是完全透明的边距，用户看不到也点不到。
        var window = FloatingWidgetPlacement.CollapsedWindow(capsule, new Point(14, 14));
        Assert.Equal(new Point(1786, 1010), window);
        Assert.True(window.X + 148 > area.Right && window.Y + 84 > area.Bottom);
    }

    [Fact]
    public void ExpandedWindowKeepsCapsuleInPlaceWhenThereIsRoom()
    {
        var area = new Rect(0, 0, 1920, 1080);
        var capsule = new Point(600, 400);
        // 展开态胶囊偏移 84 = 14 边距 + (260 面板 - 120 胶囊)/2，正是旧代码里写死的 70 的来历
        var window = FloatingWidgetPlacement.ExpandedWindow(capsule, new Size(120, 56), new Size(288, 304),
            new Point(84, 14), area);
        Assert.Equal(new Point(516, 386), window);
        Assert.Equal(capsule, new Point(window.X + 84, window.Y + 14));
    }

    [Fact]
    public void ExpandedWindowPullsPanelBackInsideOnRightAndBottomEdge()
    {
        var area = new Rect(0, 0, 1920, 1080);
        var capsule = FloatingWidgetPlacement.Snap(new Point(1890, 1070), new Size(120, 56), area);
        Assert.Equal(new Point(1800, 1024), capsule);

        var window = FloatingWidgetPlacement.ExpandedWindow(capsule, new Size(120, 56), new Size(288, 304),
            new Point(84, 14), area);
        Assert.Equal(1920 - 288, window.X);   // 展开面板整体留在屏内
        Assert.Equal(1080 - 304, window.Y);
        var visible = new Point(window.X + 84, window.Y + 14);
        Assert.True(visible.X >= area.Left && visible.X + 120 <= area.Right);
        Assert.True(visible.Y >= area.Top && visible.Y + 56 <= area.Bottom);
    }

    [Fact]
    public void ExpandedWindowSupportsNegativeCoordinateMonitor()
    {
        var area = new Rect(-1920, -200, 1920, 1080);
        var capsule = FloatingWidgetPlacement.Snap(new Point(-1910, -190), new Size(120, 56), area);
        Assert.Equal(new Point(-1920, -200), capsule);   // 吸附到副屏左上角

        var window = FloatingWidgetPlacement.ExpandedWindow(capsule, new Size(120, 56), new Size(288, 304),
            new Point(84, 14), area);
        Assert.Equal(new Point(-1920, -200), window);
        var visible = new Point(window.X + 84, window.Y + 14);
        Assert.True(visible.X >= area.Left && visible.X + 120 <= area.Right);
        Assert.True(visible.Y >= area.Top && visible.Y + 56 <= area.Bottom);
    }

    [Fact]
    public void TinyWorkAreaStillKeepsCapsuleFullyVisible()
    {
        // 工作区（200×200）比展开窗口（288×304）还小：面板注定放不下，
        // 此时优先保证胶囊完整可见 —— 它是用户唯一能抓住的东西。
        var area = new Rect(-50, 10, 200, 200);
        var capsule = new Point(30, 10);   // 贴在该工作区右上角
        var window = FloatingWidgetPlacement.ExpandedWindow(capsule, new Size(120, 56), new Size(288, 304),
            new Point(84, 14), area);
        var visible = new Point(window.X + 84, window.Y + 14);
        Assert.Equal(capsule.X, visible.X);   // 胶囊优先：宁可窗口左移越界，也不让胶囊被挤出右边
        Assert.True(visible.X + 120 <= area.Right + 0.001 && visible.Y + 56 <= area.Bottom + 0.001);
        Assert.True(window.X < area.Left);    // 越界的只有窗口左上角那点透明边距
    }
}
