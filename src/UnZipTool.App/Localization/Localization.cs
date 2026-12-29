using System.Globalization;
using System.IO;
using System.Windows;

namespace UnZipTool.App;

/// <summary>界面语言。</summary>
public enum AppLanguage
{
    /// <summary>跟随系统（中文系统用中文，其余用英文）。</summary>
    System,

    /// <summary>简体中文。</summary>
    ChineseSimplified,

    /// <summary>繁体中文（台湾 / 香港用语）。</summary>
    ChineseTraditional,

    /// <summary>英语。</summary>
    English,
}

/// <summary>
/// 界面多语言。
///
/// ## 用「中文原文」当资源键
///
/// <code>
/// &lt;sys:String x:Key="打开"&gt;打开&lt;/sys:String&gt;        中文字典
/// &lt;sys:String x:Key="打开"&gt;Open&lt;/sys:String&gt;        英文字典
/// XAML：Content="{DynamicResource 打开}"
/// </code>
///
/// 换来三个好处，代价只有一个：
///
/// · **中文字典可以自动生成** —— 键与值相同，不存在"漏写中文"的可能；
/// · **不用先给 178 条文字起 178 个键名**，省掉大量易错的命名工作；
/// · XAML 里 `{DynamicResource 打开}` 自解释，不用去查键名表。
///
/// 代价：**改动中文原文等于改键**，得同步改三处（两份字典 + 所有引用）。
/// 用 <c>tools\check-i18n.ps1</c> 可以检出这类失配。
///
/// ## 为什么用 DynamicResource
///
/// 切换语言要立即生效。StaticResource 在 XAML 加载时就把引用固定了，
/// 换掉字典也不会重查 —— 这与主题切换是同一个道理（见 AppTheme）。
/// </summary>
internal static class Localization
{
    /// <summary>
    /// 语言包所在的资源目录与文件名前缀。
    ///
    /// URI 形如 <c>pack://application:,,,/FileBox;component/Localization/Strings.zh-CN.xaml</c> ——
    /// **路径分隔符必须是斜杠**。写成点号（Localization.Strings.…）会得到
    /// 「找不到资源」的 IOException，而且这个异常发生在建窗口之前，
    /// 表现是"程序启动直接闪退"。这个坑真实踩过。
    /// </summary>
    private const string DictionaryPath = "Localization/Strings.";

    /// <summary>
    /// 语言包所在程序集名，用于把 pack URI 写成程序集限定（<c>;component</c>）。
    ///
    /// 为什么必须限定：右键 <c>--extract</c> 弹密码框时，以及单元测试宿主里，
    /// **入口程序集都不是 UnZipTool**。不限定的话 WPF 会去入口程序集里找
    /// <c>/Localization/Strings.…</c>，找不到就抛 IOException ——
    /// 而下面 <see cref="Apply"/> 的兜底是弹一个 MessageBox，等于把一个
    /// 「加载不到语言包」的静默问题变成卡住流程的对话框。
    /// </summary>
    private static readonly string AssemblyName =
        typeof(Localization).Assembly.GetName().Name ?? "UnZipTool";

    /// <summary>用于识别并移除上一次加载的语言包。</summary>
    private const string DictionaryMarker = "/Localization/Strings.";

    /// <summary>当前生效的语言（已把"跟随系统"解析成具体语言）。</summary>
    public static CultureInfo Current { get; private set; } = CultureInfo.GetCultureInfo("zh-CN");

    /// <summary>用户的语言偏好。</summary>
    public static AppLanguage Preference { get; private set; } = AppLanguage.System;

    /// <summary>语言变化通知（供需要重算文案的 ViewModel 订阅）。</summary>
    public static event EventHandler? LanguageChanged;

    /// <summary>
    /// 把语言偏好解析成具体语言。
    ///
    /// 「跟随系统」时按系统 UI 语言判断：
    /// · zh-TW / zh-HK / zh-MO → 繁体中文（港台用语）
    /// · 其余 zh（zh-CN / zh-SG…）→ 简体中文
    /// · 非中文 → 英文（国际通用兜底，比让日语用户看中文界面合理）
    /// </summary>
    public static CultureInfo Resolve(AppLanguage preference)
    {
        if (preference == AppLanguage.ChineseSimplified)
        {
            return CultureInfo.GetCultureInfo("zh-CN");
        }

        if (preference == AppLanguage.ChineseTraditional)
        {
            return CultureInfo.GetCultureInfo("zh-TW");
        }

        if (preference == AppLanguage.English)
        {
            return CultureInfo.GetCultureInfo("en-US");
        }

        var system = CultureInfo.CurrentUICulture;

        if (!system.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase))
        {
            return CultureInfo.GetCultureInfo("en-US");
        }

        // 用完整的区域名判断，不能只看 "zh" —— 繁简的差别就在区域上
        return IsTraditionalChinese(system.Name)
            ? CultureInfo.GetCultureInfo("zh-TW")
            : CultureInfo.GetCultureInfo("zh-CN");
    }

    /// <summary>判断某个区域名是否属于繁体中文地区（台 / 港 / 澳）。</summary>
    private static bool IsTraditionalChinese(string cultureName)
    {
        var name = cultureName.Replace('_', '-');

        return name.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 应用语言：换掉资源字典里的语言包。
    ///
    /// 调用后所有 <c>{DynamicResource 中文原文}</c> 会重新查找，界面立即变成目标语言。
    /// </summary>
    public static void Apply(AppLanguage preference, ResourceDictionary? appResources = null)
    {
        Preference = preference;
        Current = Resolve(preference);

        var target = appResources ?? Application.Current?.Resources;
        if (target is null)
        {
            return;
        }

        // 移除旧的（可能一个都没有 —— 首次启动）
        var merged = target.MergedDictionaries;
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            var source = merged[i].Source?.OriginalString ?? string.Empty;
            if (source.Contains(DictionaryMarker, StringComparison.OrdinalIgnoreCase))
            {
                merged.RemoveAt(i);
            }
        }

        // ─────────────────────────────────────────────────────────────
        // 语言包加载失败要有兜底。
        //
        // 界面文字现在全部是 `{DynamicResource 中文原文}` —— 字典没加载上的话，
        // 整个界面会变成一片空白（所有文字都查不到）。而且这个异常发生在建窗口之前，
        // 抛出去就是"启动闪退"，用户连提示都看不到。
        //
        // 所以这里捕获并给出一句**硬编码**的提示（此时语言包不可用，
        // 任何走字典的文案都显示不出来，只能用字面量）。
        // ─────────────────────────────────────────────────────────────
        try
        {
            // 中文（简体）是源语言，先加载它，保证每个键至少有中文兜底。
            merged.Add(new ResourceDictionary
            {
                Source = new Uri(
                    $"pack://application:,,,/{AssemblyName};component/{DictionaryPath}zh-CN.xaml",
                    UriKind.Absolute)
            });

            // ─────────────────────────────────────────────────────────
            // 判断"当前语言是不是源语言"要用**完整区域名**，不能用
            // TwoLetterISOLanguageName —— zh-TW 的两位代码同样是 "zh"，
            // 只比两位的话繁体中文会被当成源语言、语言包根本不加载，
            // 界面就一直是简体。这个 bug 真实存在过（加繁中时暴露）。
            // ─────────────────────────────────────────────────────────
            var isSourceLanguage = Current.Name.Equals("zh-CN", StringComparison.OrdinalIgnoreCase);

            if (!isSourceLanguage)
            {
                merged.Add(new ResourceDictionary
                {
                    Source = new Uri(
                        $"pack://application:,,,/{AssemblyName};component/{DictionaryPath}{Current.Name}.xaml",
                        UriKind.Absolute)
                });
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UriFormatException)
        {
            MessageBox.Show(
                $"界面语言包加载失败，界面文字可能显示为空白。\n\n"
                + $"请重新安装本程序；若问题依旧，请把下面的信息反馈给开发者：\n\n{ex.Message}",
                "文件盒子",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// 取一条文案（供 C# 代码使用）。
    ///
    /// 找不到时**返回键本身**而不是空串 —— 让缺失在界面上直接可见，
    /// 而不是变成一片空白让人以为布局坏了。
    /// </summary>
    public static string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        return Application.Current?.TryFindResource(key) as string ?? key;
    }

    /// <summary>取一条带占位符的文案并填充。</summary>
    public static string Format(string key, params object?[] args)
    {
        var template = Get(key);

        try
        {
            return string.Format(Current, template, args);
        }
        catch (FormatException)
        {
            // 占位符数量对不上时不要让界面崩，原样返回并暴露问题
            return template;
        }
    }

    /// <summary>
    /// 翻译一段**插值字符串**。
    ///
    /// <code>
    /// StatusText = Localization.T($"已就绪：{name}（共 {count} 个文件）");
    /// </code>
    ///
    /// 参数类型是 <see cref="FormattableString"/> 而不是 <see cref="string"/>：
    /// C# 编译器遇到这个类型会**保留模板与参数**，于是
    /// <c>s.Format</c> 就是 <c>"已就绪：{0}（共 {1} 个文件）"</c> —— 正好是字典的键。
    ///
    /// ## 为什么不能同时提供 T(string) 重载
    ///
    /// 两个重载并存时，**编译器会优先选 <c>string</c>**（更常见的转换），
    /// 于是插值先生效、拿到的是 "已就绪：包.zip（共 3 个文件）" 这种**已填充值**，
    /// 再拿它去查表必然查不到 —— 界面就一直是中文。
    /// 这个坑真实踩过，且现象很有迷惑性（XAML 已经是英文，只有运行时文案是中文）。
    ///
    /// 需要翻译非插值的字面量时用 <see cref="Get"/>。
    /// </summary>
    public static string T(FormattableString text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return Format(text.Format, text.GetArguments());
    }

    /// <summary>是否为中文界面（少数地方需要按语言调整排版）。</summary>
    public static bool IsChinese => Current.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
}
