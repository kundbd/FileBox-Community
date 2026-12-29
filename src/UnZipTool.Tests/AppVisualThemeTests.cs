using System.Windows;
using System.Windows.Media;
using UnZipTool.App;
using UnZipTool.App.Controls;

namespace UnZipTool.Tests;

public class AppVisualThemeTests
{
    [Fact]
    public void 空间与潮汐底图按明暗分别缓存为本地矢量图()
    {
        foreach (var dark in new[] { false, true })
        {
            foreach (var build in new Func<bool, DrawingImage>[] { ThemeSceneArtwork.Office, ThemeSceneArtwork.Tide })
            {
                var image = build(dark);
                Assert.True(image.IsFrozen && image.Width >= 1500 && image.Height > 1000);
                Assert.IsType<DrawingGroup>(image.Drawing);
                Assert.Same(image, build(dark));
                Assert.NotSame(image, build(!dark));
            }
            Assert.NotSame(ThemeSceneArtwork.Office(dark), ThemeSceneArtwork.Tide(dark));
        }
    }

    [Fact]
    public void 清简图标可独立解析且不会绘出画布()
    {
        var icons = BoxDotArtwork.Icons;
        const string expected = "extract pack docs images history theme settings open browse clear check suggest up "
            + "search edit repair desktop here help lock broken done file moon workflow schedule smart";
        Assert.Equal(expected.Split(' ').Order(), icons.Keys.Order());
        foreach (var (name, glyph) in icons)
        {
            Assert.True(glyph.Outline.IsFrozen && !glyph.Outline.Bounds.IsEmpty, name);
            foreach (var selected in new[] { false, true })
            {
                var drawing = new DrawingGroup();
                using (var context = drawing.Open())
                    BoxDotArtwork.Draw(context, name, Brushes.Black, Brushes.Blue, true, selected, 0);
                Assert.True(new Rect(0, 0, 24, 24).Contains(drawing.Bounds), name);
            }
        }
    }

    [Fact]
    public void 每个主题都可以从目录选取且预览可独立绘制()
    {
        var themes = Enum.GetValues<AppVisualTheme>();
        Assert.Equal(12, themes.Length);
        Assert.Equal(themes, ThemeCatalog.All.Select(item => item.Theme).OrderBy(value => value).ToArray());
        foreach (var theme in themes)
        {
            var entry = ThemeCatalog.For(theme);
            Assert.Equal(theme, entry.Theme);
            Assert.False(string.IsNullOrWhiteSpace(entry.Name));
            Assert.False(string.IsNullOrWhiteSpace(entry.Traditional));
            Assert.False(string.IsNullOrWhiteSpace(entry.English));
            foreach (var dark in new[] { false, true })
            {
                var preview = ThemePreviewFactory.Create(theme, dark);
                Assert.True(preview.IsFrozen);
                Assert.True(preview.Width > 0 && preview.Height > 0);
            }
        }
    }

    [Fact]
    public void 工作室共享材质无需主窗口且切走后移除()
    {
        var tokens=new ResourceDictionary(); var resources=new ResourceDictionary();
        foreach(var theme in new[] { AppVisualTheme.Paper, AppVisualTheme.Desk })
        {
            AppVisualThemePalette.Apply(theme,false,tokens,resources);
            foreach(var key in MainWindow.StudioBrushKeys)
            {
                var brush=Assert.IsType<SolidColorBrush>(resources[key]);
                Assert.True(brush.IsFrozen); Assert.Same(brush,tokens[key]);
            }
        }
        AppVisualThemePalette.Apply(AppVisualTheme.Screen,false,tokens,resources);
        foreach(var key in MainWindow.StudioBrushKeys)
        { Assert.False(resources.Contains(key)); Assert.False(tokens.Contains(key)); }
    }
    [Fact]
    public void 旧配置默认保留动效且关闭后保存不影响主题()
    {
        Assert.True(AppSettings.Deserialize("{}").AnimateDynamicBackground);
        var settings = new AppSettings { AnimateDynamicBackground=false,VisualTheme=AppVisualTheme.Purple,Accent=AppAccent.Yellow };
        var loaded=AppSettings.Deserialize(AppSettings.Serialize(settings));
        Assert.False(loaded.AnimateDynamicBackground);
        Assert.Equal(AppVisualTheme.Purple,loaded.VisualTheme);
        Assert.Equal(AppAccent.Yellow,loaded.Accent);
    }
    [Fact]
    public void 主题及配色保存不影响关闭悬浮窗和动态背景偏好()
    {
        foreach(var theme in Enum.GetValues<AppVisualTheme>())
        foreach(var accent in Enum.GetValues<AppAccent>())
        {
            var saved=new AppSettings { VisualTheme=theme,Accent=accent,Theme=AppThemeMode.Dark,
                CloseBehavior=CloseBehavior.ExitDirectly,ShowFloatingWidget=true,AnimateDynamicBackground=false };
            var read=AppSettings.Deserialize(AppSettings.Serialize(saved));
            Assert.Equal(theme,read.VisualTheme);Assert.Equal(accent,read.Accent);
            Assert.Equal(AppThemeMode.Dark,read.Theme);Assert.Equal(CloseBehavior.ExitDirectly,read.CloseBehavior);
            Assert.True(read.ShowFloatingWidget);Assert.False(read.AnimateDynamicBackground);
        }
        Assert.Equal(AppVisualTheme.Minimal,AppSettings.Deserialize("{}").VisualTheme);
        Assert.Equal(AppThemeMode.Light,AppSettings.Deserialize("{}").Theme);
    }

    [Fact]
    public void 盒与点出厂为纯白并固定使用靛蓝强调色()
    {
        var tokens = new ResourceDictionary();
        var resources = new ResourceDictionary();
        foreach (var (key, hex) in AppTheme.Light)
            tokens[key] = resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        tokens["EditorialInkBrush"] = new SolidColorBrush(Color.FromRgb(17, 17, 17));
        tokens["EditorialWhiteBrush"] = new SolidColorBrush(Colors.White);
        AppAccentTheme.Apply(AppAccent.Blue, false, tokens, resources);
        AppVisualThemePalette.Apply(AppVisualTheme.Minimal, false, tokens, resources);

        Assert.Equal(Colors.White, ((SolidColorBrush)resources["ApplicationPageBackgroundThemeBrush"]).Color);
        Assert.Equal(Color.FromRgb(0x3D, 0x4E, 0xFF), ((SolidColorBrush)resources["AccentSolidBrush"]).Color);
        Assert.Equal(Color.FromRgb(0x0F, 0x0F, 0x10), ((SolidColorBrush)resources["TextFillColorPrimaryBrush"]).Color);
        Assert.Equal(Color.FromRgb(0xE6, 0xE6, 0xE8), ((SolidColorBrush)resources["DividerStrokeColorDefaultBrush"]).Color);
        foreach (var key in new[] { "CardBackgroundFillColorDefaultBrush", "SecondaryButtonBackground", "TextControlBackground" })
            Assert.Equal(Colors.White, ((SolidColorBrush)resources[key]).Color);
    }

    [Fact]
    public void 盒与点手动深色使用参考令牌且输入表面一致()
    {
        var tokens = new ResourceDictionary();
        var resources = new ResourceDictionary();
        foreach (var (key, hex) in AppTheme.Dark)
            tokens[key] = resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        tokens["EditorialInkBrush"] = new SolidColorBrush(Color.FromRgb(17, 17, 17));
        tokens["EditorialWhiteBrush"] = new SolidColorBrush(Colors.White);
        AppAccentTheme.Apply(AppAccent.Coral, true, tokens, resources);
        AppVisualThemePalette.Apply(AppVisualTheme.Minimal, true, tokens, resources);
        Assert.Equal(Color.FromRgb(0x7C, 0x89, 0xFF), ((SolidColorBrush)resources["AccentSolidBrush"]).Color);
        Assert.Equal(Color.FromRgb(0x0C, 0x0C, 0x0E), ((SolidColorBrush)resources["ApplicationPageBackgroundThemeBrush"]).Color);
        Assert.Equal(Color.FromRgb(0xF2, 0xF2, 0xF3), ((SolidColorBrush)resources["TextFillColorPrimaryBrush"]).Color);
        foreach (var key in new[] { "CardBackgroundFillColorDefaultBrush", "TextControlBackground", "SecondaryButtonBackground" })
            Assert.Equal(((SolidColorBrush)resources["ApplicationPageBackgroundThemeBrush"]).Color,
                ((SolidColorBrush)resources[key]).Color);
    }

    [Fact]
    public void 三套主题的卡片文字对比度合格且画刷同步()
    {
        foreach(var theme in Enum.GetValues<AppVisualTheme>())
        foreach(var dark in new[]{false,true})
        foreach(var accent in Enum.GetValues<AppAccent>())
        {
            var tokens=new ResourceDictionary();var resources=new ResourceDictionary();
            foreach(var (key,hex) in dark?AppTheme.Dark:AppTheme.Light)
                tokens[key]=resources[key]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            tokens["EditorialInkBrush"]=new SolidColorBrush(Color.FromRgb(21,21,21));
            tokens["EditorialWhiteBrush"]=new SolidColorBrush(Colors.White);
            AppAccentTheme.Apply(accent,dark,tokens,resources);
            AppVisualThemePalette.Apply(theme,dark,tokens,resources);
            foreach(var surface in new[]{"Archive","Check","Assistant","Rail","Caption","NavSelected"})
            {
                var bg=(SolidColorBrush)resources["Workspace"+surface+"Brush"];
                var fg=(SolidColorBrush)resources["Workspace"+surface+"InkBrush"];
                Assert.True(Contrast(bg.Color,fg.Color)>=4.5,$"{theme}/{dark}/{accent}/{surface}: text contrast");
                Assert.True(bg.IsFrozen);Assert.True(fg.IsFrozen);
                Assert.Same(bg,tokens["Workspace"+surface+"Brush"]);
            }
            var expectedAccent = theme == AppVisualTheme.Minimal
                ? (dark ? Color.FromRgb(0x7C, 0x89, 0xFF) : Color.FromRgb(0x3D, 0x4E, 0xFF))
                : (Color)ColorConverter.ConvertFromString(AppAccentTheme.ColorHex(accent));
            Assert.Equal(expectedAccent,((SolidColorBrush)resources["AccentSolidBrush"]).Color);
            foreach(var pair in new[]{("ApplicationPageBackgroundThemeBrush","TextFillColorPrimaryBrush"),
                ("CardBackgroundFillColorDefaultBrush","TextFillColorSecondaryBrush"),
                ("SecondaryButtonBackground","SecondaryButtonForeground"),
                ("SecondaryButtonBackgroundHover","SecondaryButtonForeground"),
                ("TextControlBackground","TextControlForeground")})
            {
                var bg=((SolidColorBrush)resources[pair.Item1]).Color;
                var fg=((SolidColorBrush)resources[pair.Item2]).Color;
                Assert.True(Contrast(bg,fg)>=4.5,$"{theme}/{dark}/{pair}: control text contrast");
            }
        }
    }

    [Fact]
    public void 来回切换不会残留前一个主题资源()
    {
        foreach(var dark in new[]{false,true})
        {
            ResourceDictionary Palette(AppVisualTheme theme,ResourceDictionary? previous=null)
            {
                var resources=previous??new ResourceDictionary();var tokens=new ResourceDictionary();
                foreach(var (key,hex) in dark?AppTheme.Dark:AppTheme.Light)
                    tokens[key]=resources[key]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                tokens["EditorialInkBrush"]=new SolidColorBrush(Color.FromRgb(21,21,21));
                tokens["EditorialWhiteBrush"]=new SolidColorBrush(Colors.White);
                AppAccentTheme.Apply(AppAccent.Blue,dark,tokens,resources);
                AppVisualThemePalette.Apply(theme,dark,tokens,resources);return resources;
            }
            var reused=Palette(AppVisualTheme.Purple);
            Palette(AppVisualTheme.Minimal,reused);Palette(AppVisualTheme.Screen,reused);Palette(AppVisualTheme.Editorial,reused);
            var fresh=Palette(AppVisualTheme.Editorial);
            foreach(var key in fresh.Keys)
            {
                if(fresh[key] is SolidColorBrush expected)Assert.Equal(expected.Color,((SolidColorBrush)reused[key]).Color);
                else if (fresh[key] is LinearGradientBrush gradient)
                {
                    var actual = Assert.IsType<LinearGradientBrush>(reused[key]);
                    Assert.Equal(gradient.StartPoint, actual.StartPoint);
                    Assert.Equal(gradient.EndPoint, actual.EndPoint);
                    Assert.Equal(gradient.MappingMode, actual.MappingMode);
                    Assert.Equal(gradient.Opacity, actual.Opacity);
                    Assert.Equal(gradient.GradientStops.Select(s => (s.Color, s.Offset)), actual.GradientStops.Select(s => (s.Color, s.Offset)));
                    Assert.True(actual.IsFrozen);
                }
                else Assert.Equal(fresh[key],reused[key]);
            }
        }
    }

    private static double Contrast(Color a,Color b)
    {
        static double L(Color c)
        {
            static double Channel(byte v){var s=v/255d;return s<=.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);}
            return .2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);
        }
        var x=L(a);var y=L(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
}
