using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Halcyon.Core;

namespace Halcyon.App.Interop;

/// <summary>Windows and screens by their real pixels, which is what a drag from one window to another needs.</summary>
internal static partial class Desktop
{
    /// <summary>The top-level window you'd click at this point, of any app. Windows that let clicks through don't count.</summary>
    public static IntPtr WindowAt(Point screen) => GetAncestor(WindowFromPoint(Pixel(screen)), 2 /*GA_ROOT*/);

    /// <summary>The screen at this point without its taskbar, and its scaling (1.25 for 125%).</summary>
    public static (Box Work, double Scale) ScreenAt(Point screen)
    {
        var monitor = MonitorFromPoint(Pixel(screen), 2 /*MONITOR_DEFAULTTONEAREST*/);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(monitor, ref info);
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        return (new Box(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top), scale);
    }

    /// <summary>Puts a window (not maximized) exactly there.</summary>
    public static void Place(Window window, Box to)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        // Twice: on a screen with another scaling, the window answers the first move by resizing itself.
        for (var i = 0; i < 2; i++)
            SetWindowPos(hwnd, IntPtr.Zero, (int)to.Left, (int)to.Top, (int)to.Width, (int)to.Height, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>Moves a window without resizing or activating it.</summary>
    public static void MoveTo(IntPtr hwnd, double left, double top) =>
        SetWindowPos(hwnd, IntPtr.Zero, (int)left, (int)top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

    /// <summary>A window you can only look at: clicks go through it, it's never active, and Alt+Tab and the taskbar don't list it.</summary>
    public static void MakeClickThrough(IntPtr hwnd)
    {
        const int GWL_EXSTYLE = -20;
        const nint WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    private static Pixels Pixel(Point p) => new() { X = (int)Math.Floor(p.X), Y = (int)Math.Floor(p.Y) };

    [StructLayout(LayoutKind.Sequential)]
    private struct Pixels { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Edges { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Edges Monitor, Work; public uint Flags; }

    [LibraryImport("user32.dll")]
    private static partial IntPtr WindowFromPoint(Pixels point);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromPoint(Pixels point, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(IntPtr hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(IntPtr hwnd, int index, nint value);
}
