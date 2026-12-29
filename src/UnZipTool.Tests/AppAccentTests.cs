using System.Windows;
using System.Windows.Media;
using UnZipTool.App;

namespace UnZipTool.Tests;

public class AppAccentTests
{
    [Fact]
    public void 所有配色的按钮在正常悬停按下状态均可读()
    {
        foreach(var dark in new[]{false,true})
        foreach(var accent in Enum.GetValues<AppAccent>())
        {
            var resources=new ResourceDictionary(); var tokens=new ResourceDictionary();
            AppAccentTheme.Apply(accent,dark,tokens,resources);
            var ink=((SolidColorBrush)resources["TextOnAccentBrush"]).Color;
            foreach(var name in new[]{"AccentSolidBrush","AccentHoverBrush","AccentPressedBrush"})
            {
                var brush=(SolidColorBrush)resources[name];
                Assert.True(Contrast(brush.Color,ink)>=4.5,$"{accent}/{dark}/{name} 对比度不足");
                Assert.True(brush.IsFrozen);
                Assert.Same(brush,tokens[name]);
            }
        }
    }

    [Fact]
    public void 旧设置保留通知关闭偏好并默认珊瑚色()
    {
        var settings=AppSettings.Deserialize("{\"Theme\":\"Dark\",\"AnimateDynamicBackground\":false,\"CloseBehavior\":\"ExitDirectly\"}");
        Assert.Equal(AppAccent.Coral,settings.Accent);
        Assert.Equal(AppThemeMode.Dark,settings.Theme);
        Assert.False(settings.AnimateDynamicBackground);
        Assert.Equal(CloseBehavior.ExitDirectly,settings.CloseBehavior);
    }

    [Fact]
    public void 配色随设置序列化保留()
    {
        foreach(var accent in Enum.GetValues<AppAccent>())
        {
            var settings=new AppSettings { Accent=accent, ShowFloatingWidget=false };
            var restored=AppSettings.Deserialize(AppSettings.Serialize(settings));
            Assert.Equal(accent,restored.Accent); Assert.False(restored.ShowFloatingWidget);
        }
    }

    [Fact]
    public void 无效配色安全回退()
    {
        var resources=new ResourceDictionary();
        AppAccentTheme.Apply((AppAccent)999,false,new ResourceDictionary(),resources);
        Assert.Equal((Color)ColorConverter.ConvertFromString(AppAccentTheme.ColorHex(AppAccent.Coral)),((SolidColorBrush)resources["EditorialAccentBrush"]).Color);
    }

    private static double Contrast(Color a,Color b)
    {
        static double L(Color c)
        {
            static double Channel(byte v) {var s=v/255d; return s<=0.04045?s/12.92:Math.Pow((s+0.055)/1.055,2.4);}
            return .2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);
        }
        var x=L(a);var y=L(b); return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
}
