using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace UnZipTool.App;

/// <summary>
/// 按用户注册资源管理器菜单和“打开方式”候选项。不要写入扩展名的默认值或 UserChoice。
/// 每个命令都可能分别属于安装版或另一份便携版，移除前逐项核对完整命令。
/// </summary>
internal static class ShellIntegration
{
    private const string ClassesRoot = @"Software\Classes";
    private const string ProgId = "FileBox.Community.Archive";
    private const string ProgIdPath = ClassesRoot + "\\" + ProgId;
    private const string OpenCommand = ProgIdPath + @"\shell\open\command";
    private static readonly string[] Extensions =
    [
        ".zip", ".zipx", ".rar", ".7z",
        ".tar", ".gz", ".bz2", ".xz",
        ".tgz", ".taz", ".tbz", ".tbz2", ".tb2", ".tz2", ".txz",
        ".cbz", ".cbr",
    ];

    internal enum Status { Disabled, Other, Partial, Enabled }

    private static IEnumerable<(string Key, string Switch)> Verbs()
    {
        foreach (var ext in Extensions)
        {
            var shell = $@"{ClassesRoot}\SystemFileAssociations\{ext}\shell";
            yield return ($@"{shell}\FileBox.Community.Extract", HeadlessCommands.ExtractSwitch);
            yield return ($@"{shell}\FileBox.Community.Open", HeadlessCommands.OpenSwitch);
        }
        yield return ($@"{ClassesRoot}\*\shell\FileBox.Community.Compress", HeadlessCommands.CompressSwitch);
        yield return ($@"{ClassesRoot}\Directory\shell\FileBox.Community.Compress", HeadlessCommands.CompressSwitch);
    }

    private static string OpenWith(string extension) => $@"{ClassesRoot}\{extension}\OpenWithProgids";

    private static string FullPath(string? executable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        if (!Path.IsPathFullyQualified(executable) || executable.Contains('"'))
            throw new ArgumentException("Expected the absolute FileBox executable path.", nameof(executable));
        return Path.GetFullPath(executable);
    }

    private static string Command(string exe, string argument) => $"\"{exe}\" {argument} \"%1\"";

    private static bool Matches(object? value, string exe, string argument) =>
        value is string command && string.Equals(command, Command(exe, argument), StringComparison.OrdinalIgnoreCase);

    public static Status GetStatus(string? executable) => Inspect(new UserStore(), executable);

    internal static Status Inspect(IStore store, string? executable)
    {
        var exe = FullPath(executable);
        bool any = false, mine = false, complete = true;
        void Check(string path, string argument)
        {
            var value = store.Read(path);
            var matches = Matches(value, exe, argument);
            any |= value is not null;
            mine |= matches;
            complete &= matches;
        }

        foreach (var (key, argument) in Verbs()) Check($@"{key}\command", argument);
        Check(OpenCommand, HeadlessCommands.OpenSwitch);
        foreach (var ext in Extensions)
        {
            var value = store.Read(OpenWith(ext), ProgId);
            any |= value is not null;
            complete &= value is byte[] { Length: 0 };
        }

        if (!mine) return any ? Status.Other : Status.Disabled;
        return complete ? Status.Enabled : Status.Partial;
    }

    public static void Install(string exePath)
    {
        var culture = Localization.Resolve(AppSettings.Load().Language).Name;
        Change(store => Register(store, exePath, culture));
    }

    internal static void Register(IStore store, string executable, string culture)
    {
        var exe = FullPath(executable);
        var icon = $"\"{exe}\",0";
        string Label(string cn, string tw, string en) => culture switch
        {
            "zh-CN" => cn,
            "zh-TW" => tw,
            _ => en
        };

        // 先写命令，再写显示信息。即使后续写入失败，也能识别和清理本次写入的项。
        foreach (var (path, argument) in Verbs())
        {
            var display = argument switch
            {
                HeadlessCommands.ExtractSwitch => Label("用 FileBox CE 解压", "用 FileBox CE 解壓縮", "Extract with FileBox CE"),
                HeadlessCommands.OpenSwitch => Label("用 FileBox CE 打开", "使用 FileBox CE 開啟", "Open with FileBox CE"),
                _ => Label("用 FileBox CE 压缩", "用 FileBox CE 壓縮", "Compress with FileBox CE")
            };
            store.Write($@"{path}\command", "", Command(exe, argument));
            store.Write(path, "", display);
            store.Write(path, "Icon", icon);
            store.Write(path, "MultiSelectModel", argument == HeadlessCommands.CompressSwitch ? "Single" : "Player");
        }

        store.Write(OpenCommand, "", Command(exe, HeadlessCommands.OpenSwitch));
        store.Write(ProgIdPath, "", "FileBox Community Archive");
        store.Write(ProgIdPath, "FriendlyTypeName", "FileBox Community Archive");
        store.Write($@"{ProgIdPath}\DefaultIcon", "", icon);
        foreach (var ext in Extensions) store.Write(OpenWith(ext), ProgId, Array.Empty<byte>());
        if (Inspect(store, exe) != Status.Enabled)
            throw new IOException("FileBox Explorer registration is incomplete.");
    }

    public static void UninstallForExecutable(string? executable) => Change(store => Remove(store, executable));

    internal static void Remove(IStore store, string? executable)
    {
        var exe = FullPath(executable);
        var failures = new List<Exception>();
        void Attempt(string key, Action remove)
        {
            try { remove(); }
            catch (Exception error) when (error is UnauthorizedAccessException or SecurityException or IOException)
            {
                failures.Add(new IOException($"{key} — {error.Message}", error));
            }
        }

        void RemoveOwned(string key, string commandKey, string argument)
        {
            if (!Matches(store.Read(commandKey), exe, argument)) return;
            store.DeleteTree(key);
            if (Matches(store.Read(commandKey), exe, argument)) throw new IOException(key);
        }

        foreach (var (key, argument) in Verbs())
            Attempt(key, () => RemoveOwned(key, $@"{key}\command", argument));

        // OpenWithProgids 只包含 ProgID，没有 exe 路径。只在 ProgID 仍指向本程序时
        // 删除本程序的空值。某个候选项删除失败时保留 ProgID，便于用户重试。
        Attempt(ProgIdPath, () =>
        {
            bool OwnsProgId() => Matches(store.Read(OpenCommand), exe, HeadlessCommands.OpenSwitch);
            if (!OwnsProgId()) return;
            var before = failures.Count;
            foreach (var ext in Extensions)
            {
                var path = OpenWith(ext);
                Attempt(path, () =>
                {
                    if (store.Read(path, ProgId) is not byte[] { Length: 0 } || !OwnsProgId()) return;
                    store.DeleteValue(path, ProgId);
                    if (store.Read(path, ProgId) is byte[] { Length: 0 }) throw new IOException(path);
                });
            }

            if (before == failures.Count)
                RemoveOwned(ProgIdPath, OpenCommand, HeadlessCommands.OpenSwitch);
        });

        if (failures.Count > 0)
            throw new IOException($"FileBox ({failures.Count}) — {failures[0].Message}", new AggregateException(failures));
    }

    // 同一登录会话中，防止两份 FileBox 同时切换或清理菜单。
    private static void Change(Action<IStore> action)
    {
        using var mutex = new Mutex(false, @"Local\FileBox.Community.ShellIntegration");
        bool entered;
        try { entered = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
        catch (AbandonedMutexException) { entered = true; }
        if (!entered) throw new IOException("Another copy of FileBox is updating Explorer commands.");
        try { action(new UserStore()); }
        finally
        {
            mutex.ReleaseMutex();
            NotifyShellChanged();
        }
    }

    internal interface IStore
    {
        object? Read(string path, string name = "");
        void Write(string path, string name, object value);
        void DeleteTree(string path);
        void DeleteValue(string path, string name);
    }

    private sealed class UserStore : IStore
    {
        public object? Read(string path, string name = "")
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            if (key is null || !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return null;
            var kind = key.GetValueKind(name);
            // 不把展开后的环境变量或同数据的其他注册表类型当成本程序的命令或空值。
            if (kind is not (RegistryValueKind.String or RegistryValueKind.None)) return kind;
            return key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) ?? throw new IOException(path);
        }

        public void Write(string path, string name, object value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(path, writable: true)
                ?? throw new UnauthorizedAccessException(path);
            key.SetValue(name, value, value is byte[] ? RegistryValueKind.None : RegistryValueKind.String);
        }

        public void DeleteTree(string path) =>
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);

        public void DeleteValue(string path, string name)
        {
            using var key = Registry.CurrentUser.OpenSubKey(path, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    private const int ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    private static void NotifyShellChanged()
    {
        try { SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // 资源管理器下次刷新时仍会读取已写入的项。
        }
    }
}
