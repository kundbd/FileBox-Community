using System.IO;
using System.Windows.Shell;
using System.Xml.Linq;

namespace UnZipTool.Tests;

/// <summary>窗口标题栏内有可操作的工具，空白处仍需支持拖动。</summary>
public class MainWindowTitleBarInteractionTests
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void 帮助和工具容器显式声明可在标题栏内命中()
    {
        var root = LoadWindowXaml();
        var actions = FindByName(root, "EditorialHeaderActions");
        Assert.True(IsTrue(actions.Attribute(ChromeHitTestAttribute(root))));
    }

    [Fact]
    public void 两个入口都位于可在标题栏内命中的容器里()
    {
        var root = LoadWindowXaml();
        var actions = FindByName(root, "EditorialHeaderActions");
        var buttons = actions.Descendants().Where(item => item.Name.LocalName == "Button").ToArray();
        Assert.Equal(2, buttons.Length);
        Assert.Same(FindByName(root, "HelpButton"), buttons.Single(item => (string?)item.Attribute("Click") == "Help_Click"));
        Assert.Same(FindByName(root, "WorkspaceToolsButton"), buttons.Single(item => (string?)item.Attribute("Click") == "WorkspaceTools_Click"));
    }

    [Fact]
    public void 标题栏空白区域仍由CaptionHeight负责拖动()
    {
        var root = LoadWindowXaml();
        var chromeHitTest = ChromeHitTestAttribute(root);

        // 可命中的容器必须收敛：只有标题栏右侧窗口按钮组和 EditorialHeaderActions。
        // 若把整条 EditorialCaptionDock（或其宿主 Border）也标成可命中，空白处就拖不动窗口了。
        var marked = root.Descendants().Where(element => IsTrue(element.Attribute(chromeHitTest))).ToArray();
        var markedNames = marked
            .Select(element => (string?)element.Attribute(XamlNamespace + "Name") ?? "<匿名>")
            .ToArray();

        Assert.Contains(FindByName(root, "EditorialHeaderActions"), marked);
        Assert.DoesNotContain(FindByName(root, "EditorialCaptionDock"), marked);
        Assert.True(
            marked.Length == 2,
            $"标题栏可命中元素应为 2 个（窗口按钮组 + EditorialHeaderActions），实际 {marked.Length} 个：{string.Join(", ", markedNames)}");

        // 拖动窗口来自 WindowChrome.CaptionHeight，XAML 基线必须仍是 38（与标题栏行高一致）。
        var shellNamespace = ChromeShellNamespace();
        var chrome = root.Descendants().Single(element => element.Name == (shellNamespace + "WindowChrome"));
        Assert.Equal("38", (string?)chrome.Attribute("CaptionHeight"));
    }

    // ───────────────────────────── 解析工具 ─────────────────────────────

    private static XElement LoadWindowXaml() =>
        XDocument.Load(FindMainWindowXaml()).Root
        ?? throw new InvalidOperationException("MainWindow.xaml 缺少根元素");

    /// <summary>从测试输出目录逐级向上找仓库里的 MainWindow.xaml（与 WarehouseLockCrossProcessTests 的定位方式一致）。</summary>
    private static string FindMainWindowXaml()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "UnZipTool.App", "MainWindow.xaml");

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException(
            "未能从测试输出目录向上定位 src/UnZipTool.App/MainWindow.xaml；该测试需要从仓库源码树运行。");
    }

    private static XElement FindByName(XElement root, string name) => root
        .Descendants()
        .Single(element => (string?)element.Attribute(XamlNamespace + "Name") == name);

    private static bool IsTrue(XAttribute? attribute) =>
        attribute is not null && bool.TryParse(attribute.Value, out var value) && value;

    /// <summary>按根元素的 xmlns:shell 声明解析附加属性名，并核对它确实指向真实的 WindowChrome 类型。</summary>
    private static XName ChromeHitTestAttribute(XElement root)
    {
        var declared = root.GetNamespaceOfPrefix("shell")
            ?? throw new InvalidOperationException("MainWindow.xaml 根元素没有声明 xmlns:shell");

        Assert.Equal(ChromeShellNamespace().NamespaceName, declared.NamespaceName);

        return (declared + ("WindowChrome." + WindowChrome.IsHitTestVisibleInChromeProperty.Name));
    }

    /// <summary>WindowChrome 所在 CLR 命名空间对应的 XAML 命名空间字符串。</summary>
    private static XNamespace ChromeShellNamespace() =>
        $"clr-namespace:{typeof(WindowChrome).Namespace};assembly={typeof(WindowChrome).Assembly.GetName().Name}";
}
