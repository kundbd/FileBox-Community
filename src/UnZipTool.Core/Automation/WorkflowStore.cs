using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using UnZipTool.Core.IO;

namespace UnZipTool.Core.Automation;

/// <summary>所有实例共用的本地状态。读取时允许原子替换，修改时锁定独立文件。</summary>
public static class AutomationStateFile
{
    private static readonly UTF8Encoding Utf8WithBom = new(true, true);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Validate(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("配置文件需要完整路径。");
        ArchivePathGuard.ValidateFile(path);
    }

    // The lock file is intentionally persistent. Removing an unlocked file by name
    // would allow two processes to hold locks on separate file objects.
    public static IDisposable Acquire(string path, bool wait = true)
    {
        var lockPath = path + ".lock";
        Validate(lockPath);
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            Validate(lockPath);
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                if (!wait || elapsed.ElapsedMilliseconds >= 1500)
                    throw new IOException("另一个任务正在使用此配置或处理记录，请稍后再试。", ex);
                Thread.Sleep(25);
            }
        }
    }

    public static T? Read<T>(string path) where T : class
    {
        Validate(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream, Utf8WithBom);
            return JsonSerializer.Deserialize<T>(reader.ReadToEnd(), JsonOptions)
                ?? throw new InvalidDataException("配置或处理记录为空。");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            throw new InvalidDataException($"无法读取 {Path.GetFileName(path)}，请检查文件内容。", error);
        }
    }

    // Callers hold Acquire throughout any read-modify-write transaction.
    public static void Write<T>(string path, T value)
    {
        Validate(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        try
        {
            Validate(temporary);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(Utf8WithBom.Preamble);
                JsonSerializer.Serialize(stream, value, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            Validate(temporary);
            Validate(path);
            try { File.Move(temporary, path, overwrite: true); }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException)
            {
                throw new IOException($"无法替换 {Path.GetFileName(path)}，请检查文件权限和占用情况。{error.Message}", error);
            }
            created = false;
        }
        finally
        {
            if (created) ArchivePathGuard.DeleteTemporaryFile(temporary);
        }
    }
}

/// <summary>工作流规则仅保存可公开的目录和步骤选项，不保存密码。</summary>
public static class WorkflowStore
{
    public static string? DataDirectoryOverride { get; set; }
    public static string DataDirectory => DataDirectoryOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FileBox.Community");

    public static string OptionsPath => Path.Combine(DataDirectory, "workflow-rules.json");

    public static WorkflowOptions LoadOptions() =>
        AutomationStateFile.Read<WorkflowOptions>(OptionsPath) ?? new WorkflowOptions();

    public static void SaveOptions(WorkflowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var (valid, error) = options.Validate();
        if (!valid) throw new ArgumentException(error);
        var path = OptionsPath;
        using var transaction = AutomationStateFile.Acquire(path);
        AutomationStateFile.Write(path, options);
    }
}
