namespace Veltrix.UI.Services;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Veltrix.Core.Models;
using Microsoft.UI.Xaml.Media.Imaging;

internal static class ApplicationIcons
{
    private static readonly ConcurrentDictionary<(string Id, string? Path), Lazy<Task<byte[]?>>> Cache = new();

    public static async Task<BitmapImage?> LoadAsync(DiscoveredApplication app)
    {
        try
        {
            var bytes = await Cache.GetOrAdd((app.Id, app.Path), _ => new(() => Task.Run(() => ReadIcon(app)))).Value;
            if (bytes is null) return null;
            using var stream = new MemoryStream(bytes);
            using var source = stream.AsRandomAccessStream();
            var image = new BitmapImage();
            await image.SetSourceAsync(source);
            return image;
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Debug.WriteLine($"Could not render the icon for {app.Id}. {ex}");
            return null;
        }
    }

    private static byte[]? ReadIcon(DiscoveredApplication app)
    {
        try
        {
            var parsingName = app.Kind == "desktop" ? "shell:Desktop" :
                app.AppUserModelId is { } id ? @"shell:AppsFolder\" + id : app.Path;
            using var bitmap = (parsingName is null ? null : ReadShellIcon(parsingName)) ?? ReadExecutableIcon(app.Path);
            if (bitmap is null) return null;
            using var png = new MemoryStream();
            bitmap.Save(png, ImageFormat.Png);
            return png.ToArray();
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not read the icon for {app.Id}. {ex}");
            return null;
        }
    }

    private static Bitmap? ReadExecutableIcon(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        using var icon = Icon.ExtractAssociatedIcon(path);
        return icon?.ToBitmap();
    }

    private static Bitmap? ReadShellIcon(string parsingName)
    {
        if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, typeof(IShellItemImageFactory).GUID,
            out var factory) < 0 || factory is null) return null;
        try
        {
            if (factory.GetImage(new(96, 96), 4, out var bitmap) < 0 || bitmap == IntPtr.Zero) return null;
            try { return Bitmap.FromHbitmap(bitmap); }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Size(int width, int height)
    {
        public readonly int Width = width, Height = height;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, uint options, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);
}
