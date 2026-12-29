using System.IO;
using System.Text;
using System.Text.Json;

namespace UnZipTool.App;

/// <summary>
/// 本地外观、语言和窗口偏好。
///
/// 与自动解压的配置分开存：那是"这个功能怎么跑"的业务配置，
/// 这是"界面长什么样"的外观偏好。混在一起的话，用户想重置外观
/// 会连任务配置一起丢掉。
/// </summary>
internal sealed class AppSettings
{
    /// <summary>主题偏好；清简的出厂状态固定为纯白，深色仅由用户手动开启。</summary>
    public AppThemeMode Theme { get; set; } = AppThemeMode.Light;

    public AppAccent Accent { get; set; } = AppAccent.Coral;

    public AppVisualTheme VisualTheme { get; set; } = AppVisualTheme.Minimal;

    /// <summary>界面语言；默认跟随系统。</summary>
    public AppLanguage Language { get; set; } = AppLanguage.System;

    /// <summary>
    /// 点主窗口右上角关闭时的行为；默认「每次询问」。
    ///
    /// **兼容旧配置文件**：老版本写下的 settings.json 里没有这几个字段，
    /// 反序列化时属性初始化值会保留，于是升级后第一次关闭仍会弹询问窗，
    /// 而不是被静默收进后台（用户会以为"关不掉"）。
    /// </summary>
    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.Ask;

    public bool ShowFloatingWidget { get; set; }

    public bool AnimateDynamicBackground { get; set; } = true;

    /// <summary>
    /// 悬浮胶囊（用户看到/拖动的那个圆角条）左上角，屏幕 DIP —— **不是窗口左上角**。
    /// 窗口外面包着一圈透明边距、展开时胶囊还会在更宽的槽里重新居中，
    /// 用窗口坐标记位置会在展开/收起之间漂（旧实现就是靠写死的 +70 硬凑）。
    /// 旧版本存的是窗口坐标，差 14 DIP（= 透明边距），升级后位置基本无感，拖动一次即被吸附归位。
    /// </summary>
    public double? FloatingWidgetLeft { get; set; }

    /// <summary>悬浮胶囊左上角 Y（DIP），语义见 <see cref="FloatingWidgetLeft"/>。</summary>
    public double? FloatingWidgetTop { get; set; }

    internal static event Action<AppSettings>? Saved;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,

        // 枚举按**字符串**读写，而不是默认的数字。
        //
        // 不加这一条会踩两个坑：
        // · 配置文件里写 "Light" 反序列化会失败（默认只认数字 1），
        //   异常被下面的 catch 吞掉 → 静默回退到默认值 → 用户改了设置却没生效；
        // · 存下来的是 0/1/2，用户手工看配置文件完全不知道是什么。
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>用 UTF-8 带 BOM 写：中式 Windows 上无 BOM 的 UTF-8 会被一堆工具按 GBK 读。</summary>
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public static string FilePath => Path.Combine(AutoExtractStore.DataDirectory, "settings.json");

    internal static bool UseIsolatedDefaults { get; set; }

    /// <summary>
    /// 读取设置。文件不存在或损坏时返回默认值 ——
    /// **外观配置读不出来绝不该让软件起不来**。
    /// </summary>
    public static AppSettings Load()
    {
        // 每次返回新实例（与下面的反序列化路径一致），调用方改字段不会污染后续读取
        if (UseIsolatedDefaults)
        {
            return new AppSettings();
        }

        try
        {
            if (!File.Exists(FilePath))
            {
                return new AppSettings();
            }

            return Deserialize(File.ReadAllText(FilePath));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AutoExtractStore.DataDirectory);
            if (UseIsolatedDefaults || App.SuppressUserStateWrites) return;
            var pending = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(pending, Serialize(this), Utf8WithBom);
                File.Move(pending, FilePath, overwrite: true);
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
            Saved?.Invoke(this);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 保存失败只影响"下次启动记不住"，不值得打断用户
        }
    }

    /// <summary>
    /// 用与文件读写**完全相同**的 JSON 选项反序列化一段文本。
    ///
    /// 存在的意义：验证"旧版本写下的 settings.json 里没有 2.6 新增字段时，
    /// 仍然拿到正确默认值"，而 <see cref="FilePath"/> 指向真实用户目录，
    /// 测试不能去动它。走同一个 <see cref="JsonOptions"/> 才能证明结论有效。
    /// </summary>
    internal static AppSettings Deserialize(string json)
        => JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();

    /// <summary>用与文件读写**完全相同**的 JSON 选项序列化（测试用）。</summary>
    internal static string Serialize(AppSettings settings)
        => JsonSerializer.Serialize(settings, JsonOptions);
}
