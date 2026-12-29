using System.Windows;
using System.Windows.Media;
namespace UnZipTool.App;
internal static class BrandIcon
{
    private static ResourceDictionary? _graphics;

    /// <summary>
    /// 取主题的品牌图标。
    ///
    /// 3.6.1 → 3.7.0 的兼容点：<c>BrandGraphics.xaml</c> 里必须存在
    /// <c>Brand{主题名}</c> 键。旧四套本来就有；四套星系主题在 3.7.0 一并补齐。
    /// 万一将来又加了主题却忘了补图标，这里退回 <c>BrandEditorial</c>，
    /// 而不是让 <c>KeyNotFoundException</c> 把整个窗口的构造炸掉 ——
    /// "少一个图标"绝不能升级成"软件打不开"。
    /// </summary>
    internal static ImageSource Create(AppVisualTheme theme)
    {
        _graphics ??= new ResourceDictionary { Source = new Uri("pack://application:,,,/FileBox;component/Themes/BrandGraphics.xaml") };

        var key = "Brand" + theme;

        return _graphics.Contains(key) && _graphics[key] is ImageSource source
            ? source
            : (ImageSource)_graphics["BrandEditorial"];
    }
}
