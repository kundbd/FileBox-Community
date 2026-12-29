using System.Text.Json;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 「指定转换引擎位置」与设置持久化的测试。
///
/// 这组用例解决的是一个具体的产品缺陷：用户明明装了 LibreOffice，
/// 但程序在非常规路径下探测不到，此时必须有一个**用户能操作的出路**。
/// </summary>
public sealed class ConverterSettingsTests : IDisposable
{
    private readonly string _dir;
    private readonly string? _originalConfigured;

    public ConverterSettingsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "uzt-settings-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);

        // 这些测试会改静态状态，先存后复原，避免污染其他用例
        _originalConfigured = LibreOfficeConverterEngine.ConfiguredPath;
    }

    public void Dispose()
    {
        LibreOfficeConverterEngine.ConfiguredPath = _originalConfigured;

        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不影响结论
        }
    }

    private string SettingsPath => Path.Combine(_dir, "converter.json");

    /// <summary>造一个假的 soffice.exe 与同目录的 soffice.bin。</summary>
    private string MakeFakeSoffice(string folderName = "lo")
    {
        var dir = Path.Combine(_dir, folderName);
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "soffice.exe");
        File.WriteAllText(exe, "stub");
        File.WriteAllText(Path.Combine(dir, "soffice.bin"), "stub");
        return exe;
    }

    // ─────────────────── 指定路径被引擎采用 ───────────────────

    [Fact]
    public void 指定路径后引擎即为可用()
    {
        var fake = MakeFakeSoffice();

        LibreOfficeConverterEngine.ConfiguredPath = fake;
        var engine = new LibreOfficeConverterEngine();

        Assert.True(engine.IsAvailable);
        Assert.Equal(fake, engine.ExecutablePath);
    }

    [Fact]
    public void 指定路径优先于自动探测()
    {
        // 用户说了算：即便自动探测能找到别的，也用他指定的
        var fake = MakeFakeSoffice("custom");
        LibreOfficeConverterEngine.ConfiguredPath = fake;

        Assert.Equal(fake, new LibreOfficeConverterEngine().ExecutablePath);
    }

    [Fact]
    public void 指定了不存在的路径时退回自动探测()
    {
        LibreOfficeConverterEngine.ConfiguredPath = Path.Combine(_dir, "根本不存在", "soffice.exe");
        var engine = new LibreOfficeConverterEngine();

        // 不该因为用户填错路径就报"可用"，也不该崩
        Assert.NotEqual(LibreOfficeConverterEngine.ConfiguredPath, engine.ExecutablePath);
    }

    [Fact]
    public void 清除指定路径后不再采用它()
    {
        var fake = MakeFakeSoffice();
        LibreOfficeConverterEngine.ConfiguredPath = fake;
        Assert.Equal(fake, new LibreOfficeConverterEngine().ExecutablePath);

        LibreOfficeConverterEngine.ConfiguredPath = null;

        Assert.NotEqual(fake, new LibreOfficeConverterEngine().ExecutablePath);
    }

    // ─────────────────── 持久化 ───────────────────

    [Fact]
    public void 保存后能读回并在引擎上生效()
    {
        var fake = MakeFakeSoffice();

        ConverterSettings.Save(fake, SettingsPath);
        Assert.True(File.Exists(SettingsPath));

        // 模拟重启：清掉内存状态再读
        LibreOfficeConverterEngine.ConfiguredPath = null;
        var loaded = ConverterSettings.Load(SettingsPath);

        Assert.Equal(fake, loaded);
        Assert.Equal(fake, LibreOfficeConverterEngine.ConfiguredPath);
        Assert.True(new LibreOfficeConverterEngine().IsAvailable);
    }

    [Fact]
    public void 保存不存在的路径后读回为空()
    {
        // 用户指定过、但文件后来被删/移动 —— 不能因此报"可用"
        var ghost = Path.Combine(_dir, "已删除", "soffice.exe");
        ConverterSettings.Save(ghost, SettingsPath);

        var loaded = ConverterSettings.Load(SettingsPath);

        Assert.Null(loaded);
    }

    [Fact]
    public void 传空值时清除设置()
    {
        var fake = MakeFakeSoffice();
        ConverterSettings.Save(fake, SettingsPath);
        Assert.NotNull(ConverterSettings.Load(SettingsPath));

        ConverterSettings.Save(null, SettingsPath);

        Assert.Null(ConverterSettings.Load(SettingsPath));
    }

    [Fact]
    public void 设置文件不存在时安静返回空()
    {
        var missing = Path.Combine(_dir, "没有这个文件.json");

        var loaded = ConverterSettings.Load(missing);

        Assert.Null(loaded);
    }

    [Fact]
    public void 设置文件损坏时不抛异常()
    {
        // 设置文件坏掉绝不能影响程序启动；最坏只是"要重新指定一次"
        File.WriteAllText(SettingsPath, "{ 这不是合法 JSON ");

        var loaded = ConverterSettings.Load(SettingsPath);

        Assert.Null(loaded);
    }

    [Fact]
    public void 设置内容为空对象时返回空()
    {
        File.WriteAllText(SettingsPath, "{}");

        Assert.Null(ConverterSettings.Load(SettingsPath));
    }

    [Fact]
    public void 保存会自动创建父目录()
    {
        var nested = Path.Combine(_dir, "a", "b", "converter.json");
        var fake = MakeFakeSoffice();

        ConverterSettings.Save(fake, nested);

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void 保存的内容是合法JSON且含路径()
    {
        var fake = MakeFakeSoffice();
        ConverterSettings.Save(fake, SettingsPath);

        using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
        var value = doc.RootElement.GetProperty("SofficePath").GetString();

        Assert.Equal(fake, value);
    }

    // ─────────────────── 与门面的联动 ───────────────────

    [Fact]
    public void 指定引擎后门面即报告可用()
    {
        var fake = MakeFakeSoffice();
        var converter = new DocumentConverter();

        if (converter.IsAvailable)
        {
            // 本机本来就装了引擎，这条断言无意义
            return;
        }

        Assert.False(converter.IsAvailable);

        LibreOfficeConverterEngine.ConfiguredPath = fake;

        // 新建实例模拟"重新检测"后重新构造
        Assert.True(new DocumentConverter().IsAvailable);
    }

    [Fact]
    public void 指定引擎后也能为ODF格式选到引擎()
    {
        var fake = MakeFakeSoffice();
        LibreOfficeConverterEngine.ConfiguredPath = fake;

        var converter = new DocumentConverter();
        var engine = converter.TrySelectEngine("文档.odt");

        Assert.NotNull(engine);
        Assert.Equal(ConverterEngine.LibreOffice, engine!.Kind);
    }

    [Fact]
    public void 配置文件已移除时同步清除旧引擎路径()
    {
        ConverterSettings.Save(MakeFakeSoffice(), SettingsPath);
        File.Delete(SettingsPath);
        Assert.Null(ConverterSettings.Load(SettingsPath));
        Assert.Null(LibreOfficeConverterEngine.ConfiguredPath);
    }

    [Fact]
    public void 不将任意程序识别成文档转换器()
    {
        var application = Path.Combine(_dir, "example.exe");
        File.WriteAllText(application, "not a converter");
        ConverterSettings.Save(application, SettingsPath);
        Assert.Null(ConverterSettings.Load(SettingsPath));
        Assert.Null(LibreOfficeConverterEngine.ConfiguredPath);
    }
}
