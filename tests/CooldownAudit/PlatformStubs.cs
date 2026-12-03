using Sinh.Settings;

namespace Sinh.App;

internal static class App
{
    internal static string DataDirectory => throw new InvalidOperationException("The fixture must supply an isolated data directory.");
}

internal sealed class WindowsPower(bool conserve)
{
    internal bool Conserve => conserve;
    internal event Action? Changed { add { } remove { } }
}
