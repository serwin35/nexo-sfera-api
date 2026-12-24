using System.Runtime.CompilerServices;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// Hosts built by these tests do not watch their appsettings files: no test changes one under a running host, and on
/// recent macOS the watcher signals without end, which hangs the run or overflows the stack.
/// </summary>
internal static class NoConfigurationReload
{
    [ModuleInitializer]
    internal static void Apply() => Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
}
