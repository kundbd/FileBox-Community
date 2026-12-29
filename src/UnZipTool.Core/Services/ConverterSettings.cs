using System.IO;
using System.Text.Json;

namespace UnZipTool.Core.Services;

/// <summary>
/// 转换设置的持久化：记住用户手动指定的 soffice.exe 路径。
///
/// 为什么必须持久化：用户为"程序找不到引擎"专门点了一次「指定引擎位置」，
/// 如果下次启动又丢了，他会认为这个功能坏了 —— 而这恰恰是他为了解决
/// "检测不到"才做的操作。设置存在 <c>%LOCALAPPDATA%\FileBox.Community\converter.json</c>。
///
/// 容错原则：这个文件坏掉 / 读不出来时**绝不能影响程序启动**，
/// 最坏情况只是回到"请重新指定一次"，而不是打不开软件。
/// </summary>
public static class ConverterSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    /// <summary>设置文件路径。</summary>
    public static string DefaultFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FileBox.Community",
        "converter.json");

    /// <summary>已保存的 soffice.exe 路径；没有则为 <see langword="null"/>。</summary>
    public static string? SofficePath { get; private set; }

    /// <summary>把路径载入内存并返回。程序启动时调用一次。</summary>
    public static string? Load(string? filePath = null)
    {
        var path = filePath ?? DefaultFilePath;

        try
        {
            if (!File.Exists(path))
            {
                LibreOfficeConverterEngine.ConfiguredPath = SofficePath = null;
                return null;
            }

            var model = JsonSerializer.Deserialize<SettingsModel>(File.ReadAllText(path), JsonOptions);

            // 存了但文件已被删 / 移动 → 视为未设置，并让引擎走自动探测
            SofficePath = LibreOfficeConverterEngine.ValidLocalExecutable(model?.SofficePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or JsonException or NotSupportedException)
        {
            // 设置读不出来不是致命错误，退回自动探测即可
            SofficePath = null;
        }

        LibreOfficeConverterEngine.ConfiguredPath = SofficePath;
        return SofficePath;
    }

    /// <summary>记住一个路径（传 <see langword="null"/> 表示清除）。</summary>
    public static void Save(string? sofficePath, string? filePath = null)
    {
        SofficePath = string.IsNullOrWhiteSpace(sofficePath) ? null : sofficePath;
        LibreOfficeConverterEngine.ConfiguredPath = SofficePath;

        var path = filePath ?? DefaultFilePath;

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(
                new SettingsModel { SofficePath = SofficePath }, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 存不下来只影响"下次要重新指定"，不该让当前操作失败
        }
    }

    private sealed class SettingsModel
    {
        public string? SofficePath { get; set; }
    }
}
