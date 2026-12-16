namespace Veltrix.Core.Models;

public static class ProductData
{
    private static readonly Lazy<string> DataDirectory = new(() =>
        ResolveDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));

    public static string DirectoryPath => DataDirectory.Value;

    internal static string ResolveDirectory(string localData)
    {
        var current = Path.Combine(localData, "Veltrix");
        var previous = Path.Combine(localData, "AdaptiveComputing");
        // Adopt the existing directory in place so SQLite data, sidecars, and volume junctions stay together.
        return Directory.Exists(current) || !Directory.Exists(previous) ? current : previous;
    }
}
