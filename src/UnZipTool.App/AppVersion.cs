using System.Reflection;

namespace UnZipTool.App;

internal static class AppVersion
{
    public static string Number { get; } =
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+')[0] ?? typeof(AppVersion).Assembly.GetName().Version!.ToString(3);

    public static string Display => "v" + Number;
}
