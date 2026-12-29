using System.Windows.Media;
using UnZipTool.App;

namespace UnZipTool.Tests;

/// <summary>
/// 主题调色板完整性。
///
/// ## 为什么这条测试重要
///
/// 深浅两套调色板是两张手工维护的字典。如果深色里**漏了某个键**，
/// 注入时那个键就会保留上一次的值（浅色）—— 表现出来是"深色模式下某处文字
/// 是深灰配深底，几乎看不见"，而且很难一眼定位是哪个键漏了。
///
/// 反过来，深色里多出的键会静默失效，也是隐患。
/// 这里用集合相等把两个方向都锁住。
/// </summary>
public class AppThemeTests
{
    [Fact]
    public void 深浅两套调色板的键完全一致()
    {
        var light = AppTheme.Light.Keys.ToHashSet(StringComparer.Ordinal);
        var dark = AppTheme.Dark.Keys.ToHashSet(StringComparer.Ordinal);

        var missingInDark = light.Except(dark).OrderBy(static k => k).ToArray();
        var missingInLight = dark.Except(light).OrderBy(static k => k).ToArray();

        Assert.True(
            missingInDark.Length == 0,
            $"深色缺少这些键（会导致深色下沿用浅色值）：{string.Join(", ", missingInDark)}");

        Assert.True(
            missingInLight.Length == 0,
            $"深色多出这些键（浅色下没有对应值）：{string.Join(", ", missingInLight)}");
    }

    [Fact]
    public void 两套调色板的值都是合法颜色()
    {
        foreach (var (name, palette) in new[] { ("浅色", AppTheme.Light), ("深色", AppTheme.Dark) })
        {
            foreach (var (key, hex) in palette)
            {
                var parsed = ColorConverter.ConvertFromString(hex);
                Assert.True(parsed is Color, $"{name}的 {key} 不是合法颜色：{hex}");
            }
        }
    }

    [Fact]
    public void 同一语义在两个主题下取不同值()
    {
        // 背景色必须真的不同，否则等于深色没做
        Assert.NotEqual(
            AppTheme.Light["ApplicationPageBackgroundThemeBrush"],
            AppTheme.Dark["ApplicationPageBackgroundThemeBrush"]);

        Assert.NotEqual(
            AppTheme.Light["TextFillColorPrimaryBrush"],
            AppTheme.Dark["TextFillColorPrimaryBrush"]);
    }

    [Fact]
    public void 深色不是纯黑()
    {
        // 纯黑配白字对比度过高、久看刺眼；主流深色方案都用 #1C~#28 这一档
        var page = (Color)ColorConverter.ConvertFromString(AppTheme.Dark["ApplicationPageBackgroundThemeBrush"]);

        Assert.True(page.R > 0x10, $"深色背景过暗（{AppTheme.Dark["ApplicationPageBackgroundThemeBrush"]}），接近纯黑");
        Assert.True(page.R < 0x40, "深色背景过亮，与浅色拉不开差距");
    }

    [Fact]
    public void 深色下强调色被提亮()
    {
        // 同一个蓝在深底上会显得发闷、对比度不足，必须提亮
        var lightAccent = (Color)ColorConverter.ConvertFromString(AppTheme.Light["AccentSolidBrush"]);
        var darkAccent = (Color)ColorConverter.ConvertFromString(AppTheme.Dark["AccentSolidBrush"]);

        var lightLuma = (0.299 * lightAccent.R) + (0.587 * lightAccent.G) + (0.114 * lightAccent.B);
        var darkLuma = (0.299 * darkAccent.R) + (0.587 * darkAccent.G) + (0.114 * darkAccent.B);

        Assert.True(darkLuma > lightLuma, "深色强调色没有比浅色更亮，在深底上会发闷");
    }

    [Fact]
    public void 两个主题下背景与主文字的对比度都足够()
    {
        // 4.5:1 是 WCAG AA 对正文的要求；这里只是兜底，防止手改色值时把对比度改崩
        foreach (var (name, palette) in new[] { ("浅色", AppTheme.Light), ("深色", AppTheme.Dark) })
        {
            var bg = (Color)ColorConverter.ConvertFromString(palette["ApplicationPageBackgroundThemeBrush"]);
            var fg = (Color)ColorConverter.ConvertFromString(palette["TextFillColorPrimaryBrush"]);

            var ratio = ContrastRatio(bg, fg);
            Assert.True(ratio >= 4.5, $"{name}的主文字对比度只有 {ratio:F1}:1，低于 4.5:1");
        }
    }

    /// <summary>WCAG 相对亮度与对比度。</summary>
    private static double ContrastRatio(Color a, Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);

        var (hi, lo) = la > lb ? (la, lb) : (lb, la);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static double RelativeLuminance(Color c)
    {
        static double Channel(byte value)
        {
            var v = value / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }
}
