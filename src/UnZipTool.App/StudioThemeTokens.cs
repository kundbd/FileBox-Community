using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App;

// Application-owned material tokens work even for a standalone password dialog.
// Layout restoration only removes window-local overrides.
internal static class StudioThemeTokens
{
    private static readonly string[] Keys = ["StudioAccentBrush", "StudioAccentHoverBrush", "StudioAccentPressedBrush",
        "StudioPaperLineBrush", "StudioPaperHoverBrush", "StudioPaperPanelBrush", "StudioPaperInkBrush",
        "StudioRailTabBrush", "StudioRailTabInkBrush"];

    internal static void Apply(AppVisualTheme theme, bool dark, ResourceDictionary tokens, ResourceDictionary resources)
    {
        foreach(var key in Keys) { tokens.Remove(key); resources.Remove(key); }
        if(theme is not (AppVisualTheme.Paper or AppVisualTheme.Desk or AppVisualTheme.PostOffice)) return;
        Set("TextOnAccentBrush",Colors.White,tokens,resources);
        // 三套工作室主题各有一条强调色：Paper 朱砂红、Desk 深青绿、PostOffice 邮戳朱红。
        var accent = theme switch
        {
            AppVisualTheme.Paper => Color.FromRgb(dark ? (byte)0xC2 : (byte)0xB2, dark ? (byte)0x4A : (byte)0x3A, dark ? (byte)0x3A : (byte)0x2C),
            AppVisualTheme.PostOffice => Color.FromRgb(dark ? (byte)0xC2 : (byte)0xA8, dark ? (byte)0x44 : (byte)0x28, dark ? (byte)0x3A : (byte)0x1F),
            _ => Color.FromRgb(dark ? (byte)0x1E : (byte)0x14, dark ? (byte)0x7A : (byte)0x5A, dark ? (byte)0x6C : (byte)0x50),
        };
        Set("StudioAccentBrush",accent,tokens,resources);
        Set("StudioAccentHoverBrush",accent,tokens,resources);
        Set("StudioAccentPressedBrush",accent,tokens,resources);
        Copy("StudioPaperLineBrush","CardStrokeColorDefaultBrush",tokens,resources);
        Copy("StudioPaperHoverBrush","SecondaryButtonBackgroundHover",tokens,resources);
        Copy("StudioPaperPanelBrush","CardBackgroundFillColorDefaultBrush",tokens,resources);
        Copy("StudioPaperInkBrush","TextFillColorPrimaryBrush",tokens,resources);
        Copy("StudioRailTabBrush","WorkspaceRailBrush",tokens,resources);
        Copy("StudioRailTabInkBrush","WorkspaceRailInkBrush",tokens,resources);
    }

    private static void Copy(string key,string source,ResourceDictionary tokens,ResourceDictionary resources)
    {
        if(resources[source] is SolidColorBrush brush) Set(key,brush.Color,tokens,resources);
    }
    private static void Set(string key,Color color,ResourceDictionary tokens,ResourceDictionary resources)
    {
        var brush=new SolidColorBrush(color); brush.Freeze(); tokens[key]=resources[key]=brush;
    }
}
