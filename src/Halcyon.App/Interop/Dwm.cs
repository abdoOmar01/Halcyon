using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Halcyon.App.Interop;

/// <summary>Desktop Window Manager helpers: real blur-behind glass on Windows 11, graceful no-op elsewhere.</summary>
internal static partial class Dwm
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    public enum Backdrop { None = 1, Mica = 2, Acrylic = 3, Tabbed = 4 }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Bounds Monitor, Work; public uint Flags; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hwnd, out Bounds bounds);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(IntPtr hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(IntPtr hwnd, int index, nint value);

    /// <summary>
    /// With the glass frame extended over the whole window, DWM still paints the native min/max/close glyphs,
    /// which show through a translucent title bar. Dropping WS_SYSMENU stops that; Alt+F4 and snapping still work.
    /// WPF re-adds the style when WindowStyle changes, so call again after that.
    /// </summary>
    public static void HideNativeCaptionButtons(Window window)
    {
        const int GWL_STYLE = -16;
        const nint WS_SYSMENU = 0x00080000;
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var style = GetWindowLongPtr(hwnd, GWL_STYLE);
        if ((style & WS_SYSMENU) != 0) SetWindowLongPtr(hwnd, GWL_STYLE, style & ~WS_SYSMENU);
    }

    /// <summary>
    /// A maximized WindowChrome window hangs over the screen edge by the resize frame; this is how much to inset content (DIPs).
    /// </summary>
    public static Thickness MaximizedInset(Window window)
    {
        var dpi = (uint)Math.Round(96 * VisualTreeHelper.GetDpi(window).DpiScaleX);
        var px = GetSystemMetricsForDpi(32 /*SM_CXSIZEFRAME*/, dpi) + GetSystemMetricsForDpi(92 /*SM_CXPADDEDBORDER*/, dpi);
        var dip = px * 96.0 / dpi;
        return new Thickness(dip);
    }

    /// <summary>
    /// The same in full screen, measured: the system's numbers can be a pixel off, which would show as a line around the page.
    /// </summary>
    public static Thickness FullScreenInset(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowRect(hwnd, out var w) || !GetMonitorInfo(MonitorFromWindow(hwnd, 2 /*MONITOR_DEFAULTTONEAREST*/), ref monitor))
            return MaximizedInset(window);
        var (m, scale) = (monitor.Monitor, VisualTreeHelper.GetDpi(window).DpiScaleX);
        double Over(int px) => Math.Max(0, px) / scale;
        return new Thickness(Over(m.Left - w.Left), Over(m.Top - w.Top), Over(w.Right - m.Right), Over(w.Bottom - m.Bottom));
    }

    /// <summary>Windows 11 22H2+ supports DWMWA_SYSTEMBACKDROP_TYPE.</summary>
    public static bool SupportsBackdrop => Environment.OSVersion.Version.Build >= 22621;

    /// <summary>Applies a system backdrop. Returns false if unsupported (caller should paint an opaque fallback).</summary>
    public static bool Apply(Window window, Backdrop backdrop, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var source = HwndSource.FromHwnd(hwnd);

        var darkFlag = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));

        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

        if (!SupportsBackdrop) return false;

        // Let the DWM surface show through WPF's composition target.
        if (source?.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);

        var type = (int)backdrop;
        return DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int)) == 0;
    }
}
