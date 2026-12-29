using System.IO;

namespace UnZipTool.App.Services;

internal static class CrashDiagnostics
{
    internal static void Write(Exception error, string source)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileBox.Community", "Logs");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "crash.txt");
            if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                File.Move(path, Path.Combine(folder, "crash.previous.txt"), true);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} [{source}]{Environment.NewLine}{error.GetType().FullName} (0x{error.HResult:X8}) {error.StackTrace}{Environment.NewLine}");
        }
        catch { }
    }
}
