using System.IO;
using UnZipTool.App;
using static UnZipTool.App.ShellIntegration;

namespace UnZipTool.Tests;

/// <summary>Exercises registration and cleanup without using the user's registry or Explorer.</summary>
public sealed class ShellIntegrationTests
{
    private const string Root = @"Software\Classes\";
    private const string ProgId = "FileBox.Community.Archive";
    private const string ProgCommand = Root + ProgId + @"\shell\open\command";
    private const string Zip = Root + @"SystemFileAssociations\.zip\shell\FileBox.Community.Extract";
    private const string Rar = Root + @"SystemFileAssociations\.rar\shell\FileBox.Community.Open";
    private const string Folder = Root + @"Directory\shell\FileBox.Community.Compress";
    private const string OpenWith = Root + @".7z\OpenWithProgids";
    private static readonly string Mine = Path.Combine(Path.GetTempPath(), "文件 盒子", "FileBox.exe");
    private static readonly string Other = Path.Combine(Path.GetTempPath(), "Portable", "FileBox.exe");
    private readonly MemoryStore _store = new();

    private static string Command(string exe, string argument) => $"\"{exe}\" {argument} \"%1\"";

    [Theory]
    [InlineData("zh-CN", "用 FileBox CE 解压")]
    [InlineData("zh-TW", "用 FileBox CE 解壓縮")]
    [InlineData("en-US", "Extract with FileBox CE")]
    public void CommandsRoundTripWithoutChangingDefaults(string language, string label)
    {
        _store.Write(Root + ".zip", "", "SelectedApp");
        _store.Write(OpenWith, "AnotherApp", new byte[] { 42 });
        _store.Write(Zip + ".other", "", "Independent");
        Assert.Equal(Status.Disabled, Inspect(_store, Mine));

        Register(_store, Mine, language);
        Assert.Equal(Status.Enabled, Inspect(_store, Mine));
        Assert.Equal(Status.Other, Inspect(_store, Other));
        Assert.Equal(label, _store.Read(Zip));
        Assert.Equal("Player", _store.Read(Zip, "MultiSelectModel"));
        Assert.Equal("Single", _store.Read(Folder, "MultiSelectModel"));
        Assert.Equal(Command(Mine, "--extract"), _store.Read(Zip + @"\command"));
        Assert.Equal(Command(Mine, "--open"), _store.Read(Rar + @"\command"));
        Assert.Equal(Command(Mine, "--compress"), _store.Read(Folder + @"\command"));
        Assert.Equal(Command(Mine, "--open"), _store.Read(ProgCommand));
        Assert.Equal(37, _store.CountSuffix("\\command\0")); // 34 archive, two compress, one ProgID
        Assert.Equal(17, _store.CountSuffix("OpenWithProgids\0" + ProgId));

        Remove(_store, Mine.ToUpperInvariant());
        Remove(_store, Mine);
        Assert.Equal(Status.Disabled, Inspect(_store, Mine));
        Assert.Equal(3, _store.Count);
        Assert.Equal("SelectedApp", _store.Read(Root + ".zip"));
        Assert.Equal(new byte[] { 42 }, Assert.IsType<byte[]>(_store.Read(OpenWith, "AnotherApp")));
        Assert.Equal("Independent", _store.Read(Zip + ".other"));
    }

    [Theory]
    [InlineData(Zip + @"\command", "--extract")]
    [InlineData(Rar + @"\command", "--open")]
    [InlineData(Folder + @"\command", "--compress")]
    [InlineData(ProgCommand, "--open")]
    public void EachCommandHasItsOwnOwner(string path, string argument)
    {
        Register(_store, Mine, "en-US");
        _store.Write(path, "", Command(Other, argument));
        Assert.Equal(Status.Partial, Inspect(_store, Mine));
        Remove(_store, Mine);
        Assert.Equal(Status.Other, Inspect(_store, Mine));
        Assert.Equal(Command(Other, argument), _store.Read(path));
        Assert.Equal(1, _store.CountSuffix("\\command\0"));
        Assert.Equal(path == ProgCommand ? 17 : 0, _store.CountSuffix("OpenWithProgids\0" + ProgId));
        Remove(_store, Other);
        Assert.Equal(0, _store.Count);
    }

    [Theory]
    [InlineData("--open \"%2\"")]
    [InlineData("--extract \"%1\"")]
    [InlineData("--open \"%1\" --other")]
    [InlineData("")]
    public void MatchingOnlyTheExecutableIsInsufficient(string arguments)
    {
        var command = $"\"{Mine}\" {arguments}";
        _store.Write(ProgCommand, "", command);
        _store.Write(OpenWith, ProgId, Array.Empty<byte>());
        Remove(_store, Mine);
        Assert.Equal(command, _store.Read(ProgCommand));
        Assert.NotNull(_store.Read(OpenWith, ProgId));
    }

    [Fact]
    public void InterruptedHandoverLeavesThePreviousCopyInControlOfItsRemainingCommands()
    {
        Register(_store, Other, "zh-CN");
        _store.Denied.Add(Rar);
        Assert.Throws<UnauthorizedAccessException>(() => Register(_store, Mine, "en-US"));
        _store.Denied.Clear();
        Remove(_store, Mine);
        Assert.Null(_store.Read(Zip + @"\command"));
        Assert.Equal(Command(Other, "--compress"), _store.Read(Folder + @"\command"));
        Assert.Equal(Command(Other, "--open"), _store.Read(ProgCommand));
        Assert.Equal(Status.Partial, Inspect(_store, Other));
        Register(_store, Mine, "en-US");
        Remove(_store, Other);
        Assert.Equal(Status.Enabled, Inspect(_store, Mine));
    }

    [Fact]
    public void ReportsAllDenialsKeepsRetryPossibleAndRemovesUnaffectedActions()
    {
        Register(_store, Mine, "en-US");
        _store.Denied.UnionWith([Zip, OpenWith]);
        var failure = Assert.Throws<IOException>(() => Remove(_store, Mine));
        var errors = Assert.IsType<AggregateException>(failure.InnerException).InnerExceptions;
        Assert.Equal(2, errors.Count);
        Assert.Null(_store.Read(Folder + @"\command"));
        Assert.NotNull(_store.Read(Zip + @"\command"));
        Assert.NotNull(_store.Read(OpenWith, ProgId));
        Assert.NotNull(_store.Read(ProgCommand));
        Assert.Equal(Status.Partial, Inspect(_store, Mine));
        _store.Denied.Clear();
        Remove(_store, Mine);
        Assert.Equal(0, _store.Count);
    }

    [Fact]
    public void FailedDeletionMustBeReportedEvenWhenTheStoreDidNotThrow()
    {
        Register(_store, Mine, "en-US");
        _store.IgnoredPath = OpenWith;
        Assert.Throws<IOException>(() => Remove(_store, Mine));
        Assert.NotNull(_store.Read(OpenWith, ProgId));
        Assert.NotNull(_store.Read(ProgCommand));
        _store.IgnoredPath = null;
        Remove(_store, Mine);
        Assert.Equal(0, _store.Count);
    }

    [Fact]
    public void AnUnexpectedOpenWithValueIsNeverTreatedAsOurEmptyMarker()
    {
        Register(_store, Mine, "en-US");
        _store.Write(OpenWith, ProgId, "custom metadata");
        Assert.Equal(Status.Partial, Inspect(_store, Mine));
        Remove(_store, Mine);
        Assert.Equal("custom metadata", _store.Read(OpenWith, ProgId));
        Assert.Equal(1, _store.Count);
    }

    [Fact]
    public void MissingExecutableDoesNotAuthorizeRemoval()
    {
        Register(_store, Mine, "en-US");
        Assert.ThrowsAny<ArgumentException>(() => Remove(_store, null));
        Assert.ThrowsAny<ArgumentException>(() => Remove(_store, "FileBox.exe"));
        Assert.Equal(Status.Enabled, Inspect(_store, Mine));
    }

    private sealed class MemoryStore : IStore
    {
        private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Denied { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? IgnoredPath { get; set; }
        public int Count => _values.Count;

        public int CountSuffix(string suffix) =>
            _values.Keys.Count(key => key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        public object? Read(string path, string name = "") => _values.GetValueOrDefault(path + "\0" + name);

        public void Write(string path, string name, object value)
        {
            if (Denied.Contains(path)) throw new UnauthorizedAccessException(path);
            _values[path + "\0" + name] = value;
        }

        public void DeleteTree(string path)
        {
            if (Denied.Contains(path)) throw new UnauthorizedAccessException(path);
            foreach (var key in _values.Keys.Where(k =>
                k.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith(path + "\0", StringComparison.OrdinalIgnoreCase)).ToArray())
                _values.Remove(key);
        }

        public void DeleteValue(string path, string name)
        {
            if (Denied.Contains(path)) throw new IOException(path);
            if (path == IgnoredPath) return;
            _values.Remove(path + "\0" + name);
        }
    }
}
