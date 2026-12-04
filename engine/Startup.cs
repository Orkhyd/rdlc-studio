using System.Runtime.CompilerServices;

namespace RdlcStudio.Engine;

internal static class Startup
{
#pragma warning disable CA2255 // hosts must not have to remember this call
    [ModuleInitializer]
    internal static void Init() => TypeHints.Register();
#pragma warning restore CA2255
}
