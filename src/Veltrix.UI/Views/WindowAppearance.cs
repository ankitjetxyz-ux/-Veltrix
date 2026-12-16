namespace Veltrix.UI.Views;

using System.IO;
using System.Text.Json;
using Veltrix.Core.Models;

internal sealed record WindowAppearance
{
    private static readonly string FileName = Path.Combine(ProductData.DirectoryPath, "window.json");

    public int Theme { get; init; } = 1;
    public int Accent { get; init; }
    public int GlassTint { get; init; } = 1;
    public bool Solid { get; init; }
    public bool Pinned { get; init; }
    public bool Snap { get; init; }
    public bool RememberPosition { get; init; } = true;
    public bool ReduceMotion { get; init; }
    public bool KeepInTray { get; init; } = true;
    public bool EnergySaverNotifications { get; init; } = true;
    public int GraphicsQuality { get; init; }
    public WindowHotkeySettings Hotkeys { get; init; } = new();
    public int Startup { get; init; }
    public WindowPosition? Dashboard { get; init; }
    public WindowPosition? Sidebar { get; init; }

    public static WindowAppearance Load()
    {
        try { return JsonSerializer.Deserialize<WindowAppearance>(File.ReadAllText(FileName)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            var temporary = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, FileName, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}

internal sealed record WindowPosition(int X, int Y, int? Width = null, int? Height = null);
