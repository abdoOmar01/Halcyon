using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>
/// Remembers each site's icon (one small PNG per host in %LOCALAPPDATA%\Halcyon\Favicons), so restored tabs and
/// fresh navigations show the right icon straight away instead of a globe.
/// </summary>
internal static class FaviconCache
{
    private static readonly string Folder = Path.Combine(AppPaths.Root, "Favicons");
    private static readonly Dictionary<string, ImageSource?> Memory = new(StringComparer.OrdinalIgnoreCase);

    private static string? HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.Host : null;

    private static string FileFor(string host) =>
        Path.Combine(Folder, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(host.ToLowerInvariant())))[..20] + ".png");

    public static ImageSource? Get(string? url)
    {
        if (HostOf(url) is not { } host) return null;
        if (Memory.TryGetValue(host, out var cached)) return cached;
        ImageSource? image = null;
        try
        {
            var file = FileFor(host);
            if (File.Exists(file)) image = Decode(File.ReadAllBytes(file));
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException) { }
        Memory[host] = image;
        return image;
    }

    /// <summary>A site's remembered icon for Halcyon's own pages: the image itself, as an address. Null if there's none.</summary>
    public static string? DataUri(string? url)
    {
        if (HostOf(url) is not { } host) return null;
        try
        {
            var file = new FileInfo(FileFor(host));
            return file is { Exists: true, Length: > 0 and < 256 * 1024 } ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(file.FullName)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Stores a site's icon (PNG bytes) and returns it ready for display.
    /// <paramref name="remember"/> is false in private windows: the icon is shown but not kept.</summary>
    public static ImageSource? Put(string? url, byte[] png, bool remember = true)
    {
        ImageSource? image;
        try { image = Decode(png); }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException) { return null; }
        if (remember && HostOf(url) is { } host)
        {
            Memory[host] = image;
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllBytes(FileFor(host), png);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return image;
    }

    private static BitmapImage Decode(byte[] png)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = 32;
        bmp.StreamSource = new MemoryStream(png);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
