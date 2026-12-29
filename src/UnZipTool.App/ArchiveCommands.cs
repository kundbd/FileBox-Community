using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using UnZipTool.Core.Services;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Models;

namespace UnZipTool.App;

/// <summary>Noninteractive automation. Exit 0 success, 2 invalid arguments, 3 operation failed, 5 partial recovery, 130 cancelled.</summary>
internal static class ArchiveCommands
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint processId);
    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || !string.Equals(args[0], "--archive", StringComparison.OrdinalIgnoreCase)) return false;
        AttachConsole(uint.MaxValue);
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
        exitCode = RunAsync(args.Skip(1).ToArray()).GetAwaiter().GetResult(); return true;
    }
    private static ArchiveWriteFormat? InferFormat(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        if (name.EndsWith(".tar.gz", StringComparison.Ordinal)) return ArchiveWriteFormat.TarGz;
        if (name.EndsWith(".tar.bz2", StringComparison.Ordinal)) return ArchiveWriteFormat.TarBz2;
        return Path.GetExtension(name) switch
        {
            ".zip" => ArchiveWriteFormat.Zip,
            ".7z" => ArchiveWriteFormat.SevenZip,
            ".tar" => ArchiveWriteFormat.Tar,
            ".tgz" => ArchiveWriteFormat.TarGz,
            ".tbz2" => ArchiveWriteFormat.TarBz2,
            ".gz" => ArchiveWriteFormat.Gz,
            _ => null
        };
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        var json = args.Contains("--json");
        void Result(bool ok, string message, object? data = null)
        {
            if (json) Console.WriteLine(JsonSerializer.Serialize(new { ok, message, data }));
            else (ok ? Console.Out : Console.Error).WriteLine(message);
        }
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.CancelKeyPress += cancel;
        string? password = null;
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                Result(true, "文件盒子自动化：check 包 | create 新压缩包 来源… | extract 包 新目录 | recover ZIP 新目录\n选项：--json --password-env 变量名；create 默认按后缀选择格式，可用 --format zip|7z|tar|targz|tarbz2|gz。--protect-names 仅适用于加密 ZIP。\n退出码：0 成功，2 参数错误，3 操作失败，5 部分恢复，130 取消。"); return 0;
            }
            var verb = args[0];
            var paths = new List<string>();
            var format = ArchiveWriteFormat.Zip;
            var protect = false;
            var optionsSeen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 1; i < args.Length; i++)
            {
                if (args[i].StartsWith("--", StringComparison.Ordinal) && !optionsSeen.Add(args[i]))
                    throw new ArgumentException("同一选项不能重复使用。");
                switch (args[i])
                {
                    case "--json": break;
                    case "--protect-names": protect = true; break;
                    case "--password-env":
                        if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
                            throw new ArgumentException("--password-env 缺少变量名称。");
                        password = Environment.GetEnvironmentVariable(args[i]);
                        if (string.IsNullOrEmpty(password)) throw new ArgumentException("指定密码环境变量不存在或为空。");
                        break;
                    case "--format":
                        if (++i >= args.Length) throw new ArgumentException("--format 缺少格式。");
                        format = args[i] switch { "zip" => ArchiveWriteFormat.Zip, "tar" => ArchiveWriteFormat.Tar,
                            "targz" => ArchiveWriteFormat.TarGz, "tarbz2" => ArchiveWriteFormat.TarBz2, "gz" => ArchiveWriteFormat.Gz,
                            "7z" => ArchiveWriteFormat.SevenZip,
                            _ => throw new ArgumentException("不支持的创建格式。") }; break;
                    default:
                        if (args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException("未知选项。");
                        paths.Add(args[i]); break;
                }
            }
            if (verb is not ("check" or "create" or "extract" or "recover")) throw new ArgumentException("未知命令。");
            if (verb == "check" && paths.Count != 1 || verb != "check" && paths.Count < 2 || verb is "extract" or "recover" && paths.Count != 2)
                throw new ArgumentException("参数数量不正确；使用 --archive help 查看示例。");
            if (verb != "create" && (protect || optionsSeen.Contains("--format"))) throw new ArgumentException("创建选项只能用于 create。");
            if (verb == "check")
            {
                var checkedArchive = await new ArchiveCheckService().CheckAsync(paths[0], password, token: cts.Token);
                Result(true, checkedArchive.Describe(), checkedArchive); return 0;
            }
            if (verb == "create")
            {
                var inferred = InferFormat(paths[0]);
                if (!optionsSeen.Contains("--format"))
                    format = inferred ?? throw new ArgumentException("请使用支持的文件扩展名或通过 --format 指定输出格式。");
                else if (inferred.HasValue && inferred.Value != format)
                    throw new ArgumentException("输出扩展名与 --format 不一致。请检查文件名。");
                if (File.Exists(paths[0]) || Directory.Exists(paths[0])) throw new IOException("输出已存在；自动化不会覆盖成品。");
                var creator = new ArchiveCreateService(); var sources = paths.Skip(1).ToArray();
                if (sources.Any(p => !File.Exists(p) && !Directory.Exists(p))) throw new ArgumentException("有来源路径不存在。");
                var options = new ArchiveCreateOptions(sources, paths[0], format, Password: password);
                var created = await NewArchive.CreateAsync(creator, options, token: cts.Token, protectNames: protect);
                Result(true, created.Describe(), created); return 0;
            }
            if (File.Exists(paths[1]) || Directory.Exists(paths[1])) throw new IOException("目标必须是尚不存在的新目录。");
            if (verb == "recover")
            {
                var result = await new ZipRecoveryService().RecoverAsync(paths[0], paths[1], password, token: cts.Token);
                Result(result.Issues.Count == 0, result.Describe(), result); return result.Issues.Count == 0 ? 0 : 5;
            }
            var service = new ArchiveService();
            // Extract to an owned staging directory, so failure does not leave a half-populated user destination.
            var destination = Path.GetFullPath(paths[1]);
            await NewDirectoryExtraction.ExtractAsync(service, paths[0], destination, password, cts.Token, verify: true);
            Result(true, "已解压到新目录。", new { destination }); return 0;
        }
        catch (OperationCanceledException) { Result(false, "已取消。"); return 130; }
        catch (ArgumentException e) { Result(false, e.Message); return 2; }
        catch (Exception e) { Result(false, "操作失败：" + e.Message); return 3; }
        finally { password = null; Console.CancelKeyPress -= cancel; }
    }
}
