using UnZipTool.App;
using UnZipTool.App.Background;

namespace UnZipTool.Tests;

/// <summary>
/// 关闭行为与通知开关的持久化 + 关闭询问的纯逻辑。
///
/// 这些用例存在的理由很实在：
/// · 旧配置文件里**没有** 2.6 新增字段，如果默认值给错，老用户升级后
///   第一次关窗就可能被静默收进后台（"关不掉"）或者被直接退出（丢提醒）；
/// · 「记住 + 取消」如果被误写成持久化，用户的窗口就会从此关不掉。
/// </summary>
public sealed class CloseBehaviorTests
{
    // ───────────────────────── 旧 JSON 兼容 ─────────────────────────

    [Fact]
    public void 旧配置文件没有新增字段时使用默认值()
    {
        var legacy = """
        {
          "Theme": "Dark",
          "Language": "English"
        }
        """;

        var settings = AppSettings.Deserialize(legacy);

        Assert.Equal(AppThemeMode.Dark, settings.Theme);
        Assert.Equal(AppLanguage.English, settings.Language);

        Assert.Equal(CloseBehavior.Ask, settings.CloseBehavior);
        Assert.False(settings.ShowFloatingWidget);
        Assert.True(settings.AnimateDynamicBackground);
    }

    [Fact]
    public void 默认询问关闭且悬浮窗关闭()
    {
        var settings = AppSettings.Deserialize("{}");

        Assert.Equal(CloseBehavior.Ask, settings.CloseBehavior);
        Assert.False(settings.ShowFloatingWidget);
        Assert.True(settings.AnimateDynamicBackground);
    }

    [Fact]
    public void 关闭行为按字符串写入并可以读回()
    {
        var original = new AppSettings
        {
            CloseBehavior = CloseBehavior.MinimizeToBackground,
            ShowFloatingWidget = false,
            AnimateDynamicBackground = true,
        };

        var json = AppSettings.Serialize(original);

        // 枚举写成可读的字符串，而不是 0/1/2 —— 用户手工看配置文件能看懂。
        Assert.Contains("MinimizeToBackground", json, StringComparison.Ordinal);

        var restored = AppSettings.Deserialize(json);

        Assert.Equal(CloseBehavior.MinimizeToBackground, restored.CloseBehavior);
        Assert.False(restored.ShowFloatingWidget);
        Assert.True(restored.AnimateDynamicBackground);
    }

    [Fact]
    public void 悬浮窗与动态背景的设置互相独立()
    {
        var onlyMotion = AppSettings.Deserialize(AppSettings.Serialize(new AppSettings
        {
            ShowFloatingWidget = false,
            AnimateDynamicBackground = true,
        }));

        Assert.False(onlyMotion.ShowFloatingWidget);
        Assert.True(onlyMotion.AnimateDynamicBackground);

        var onlyWidget = AppSettings.Deserialize(AppSettings.Serialize(new AppSettings
        {
            ShowFloatingWidget = true,
            AnimateDynamicBackground = false,
        }));

        Assert.True(onlyWidget.ShowFloatingWidget);
        Assert.False(onlyWidget.AnimateDynamicBackground);
    }

    // ───────────────────────── 关闭询问计划器 ─────────────────────────

    [Fact]
    public void 选取消时一律取消关闭且不写设置()
    {
        foreach (var remember in new[] { true, false })
        {
            var result = new CloseChoiceResult(CloseChoice.Cancel, remember);

            Assert.True(CloseChoicePlanner.CancelsClose(result.Choice));
            Assert.False(CloseChoicePlanner.ExitsApplication(result.Choice));
            Assert.Null(CloseChoicePlanner.ResolveRememberedBehavior(result));
        }
    }

    [Fact]
    public void 保留后台并勾记住会持久化为保留后台()
    {
        var result = new CloseChoiceResult(CloseChoice.KeepInBackground, Remember: true);

        Assert.Equal(CloseBehavior.MinimizeToBackground, CloseChoicePlanner.ResolveRememberedBehavior(result));
        Assert.True(CloseChoicePlanner.CancelsClose(result.Choice));
        Assert.False(CloseChoicePlanner.ExitsApplication(result.Choice));
    }

    [Fact]
    public void 退出并勾记住会持久化为直接退出()
    {
        var result = new CloseChoiceResult(CloseChoice.Exit, Remember: true);

        Assert.Equal(CloseBehavior.ExitDirectly, CloseChoicePlanner.ResolveRememberedBehavior(result));
        Assert.False(CloseChoicePlanner.CancelsClose(result.Choice));
        Assert.True(CloseChoicePlanner.ExitsApplication(result.Choice));
    }

    [Fact]
    public void 没勾记住时这一次的选择不写进设置()
    {
        Assert.Null(CloseChoicePlanner.ResolveRememberedBehavior(
            new CloseChoiceResult(CloseChoice.KeepInBackground, Remember: false)));

        Assert.Null(CloseChoicePlanner.ResolveRememberedBehavior(
            new CloseChoiceResult(CloseChoice.Exit, Remember: false)));
    }

    // ───────────────────────── 内存设置存储 ─────────────────────────

    [Fact]
    public void 内存设置存储不落盘且记录保存次数()
    {
        var store = new InMemoryAppSettingsStore();

        Assert.Equal(0, store.SaveCount);
        Assert.Equal(CloseBehavior.Ask, store.Load().CloseBehavior);

        var settings = store.Load();
        settings.CloseBehavior = CloseBehavior.ExitDirectly;
        store.Save(settings);

        Assert.Equal(1, store.SaveCount);
        Assert.Equal(CloseBehavior.ExitDirectly, store.Load().CloseBehavior);
    }
}
