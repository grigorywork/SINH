namespace Sinh.App;

internal static class AssetUris
{
    internal static Uri Base { get; } = new("pack://application:,,,/SITHI;component/");
    internal static Uri AppIcon { get; } = For("Assets/sithi.ico");
    internal static Uri For(string path) => new(Base, path);
}
