using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Halcyon.App.Interop;

/// <summary>
/// Windows 11 shows its Snap Layouts over a window's maximize button, once the window says where that is. WPF gets no mouse
/// input there from then on, so this also handles the button's click, and its looks through <see cref="IsHotProperty"/> and
/// <see cref="IsDownProperty"/> (the CaptionButton style shows them like IsMouseOver and IsPressed).
/// </summary>
internal sealed partial class SnapLayouts : IDisposable
{
    public static bool Supported => Environment.OSVersion.Version.Build >= 22000;

    public static readonly DependencyProperty IsHotProperty =
        DependencyProperty.RegisterAttached("IsHot", typeof(bool), typeof(SnapLayouts), new PropertyMetadata(false));
    public static readonly DependencyProperty IsDownProperty =
        DependencyProperty.RegisterAttached("IsDown", typeof(bool), typeof(SnapLayouts), new PropertyMetadata(false));

    public static bool GetIsHot(DependencyObject o) => (bool)o.GetValue(IsHotProperty);
    public static void SetIsHot(DependencyObject o, bool value) => o.SetValue(IsHotProperty, value);
    public static bool GetIsDown(DependencyObject o) => (bool)o.GetValue(IsDownProperty);
    public static void SetIsDown(DependencyObject o, bool value) => o.SetValue(IsDownProperty, value);

    private const int WM_NCHITTEST = 0x0084, WM_NCMOUSEMOVE = 0x00A0, WM_NCLBUTTONDOWN = 0x00A1, WM_NCLBUTTONUP = 0x00A2,
        WM_NCLBUTTONDBLCLK = 0x00A3, WM_NCMOUSELEAVE = 0x02A2;
    private const int HTMAXBUTTON = 9;

    private readonly HwndSource _source;
    private readonly Button _button;
    private readonly Action _click;

    public SnapLayouts(HwndSource source, Button button, Action click)
    {
        (_source, _button, _click) = (source, button, click);
        _source.AddHook(OnMessage); // the last hook added is asked first, so before WindowChrome's
    }

    public void Dispose()
    {
        _source.RemoveHook(OnMessage);
        Leave();
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_NCHITTEST when IsOverButton(lParam):
                handled = true;
                return HTMAXBUTTON;

            // The window has two of these buttons, one for each layout: only the one under the mouse reacts.
            case WM_NCMOUSEMOVE:
                if (wParam == HTMAXBUTTON && IsOverButton(lParam)) Enter(hwnd);
                else Leave();
                break;

            case WM_NCMOUSELEAVE:
                Leave();
                break;

            // Kept from Windows, which would track the press as one on its own button. The second press of two quick
            // clicks comes as a double click.
            case WM_NCLBUTTONDOWN or WM_NCLBUTTONDBLCLK when wParam == HTMAXBUTTON && IsOverButton(lParam):
                SetIsDown(_button, true);
                handled = true;
                break;

            case WM_NCLBUTTONUP when wParam == HTMAXBUTTON && IsOverButton(lParam):
                handled = true;
                if (!GetIsDown(_button)) break; // pressed somewhere else
                Leave(); // the button moves away with the window's edge
                _click();
                break;
        }
        return IntPtr.Zero;
    }

    private void Enter(IntPtr hwnd)
    {
        if (GetIsHot(_button)) return;
        SetIsHot(_button, true);
        var track = new TrackMouse { Size = Marshal.SizeOf<TrackMouse>(), Flags = TME_LEAVE | TME_NONCLIENT, Window = hwnd };
        TrackMouseEvent(ref track);
    }

    private void Leave()
    {
        SetIsHot(_button, false);
        SetIsDown(_button, false);
    }

    private bool IsOverButton(IntPtr lParam)
    {
        if (!_button.IsVisible || PresentationSource.FromVisual(_button) is null) return false;
        var xy = lParam.ToInt64();
        var point = _button.PointFromScreen(new Point((short)(xy & 0xFFFF), (short)((xy >> 16) & 0xFFFF))); // signed: a screen can be left of the main one
        if (!new Rect(_button.RenderSize).Contains(point)) return false;
        // Not while something is drawn over it.
        return _source.RootVisual is UIElement root
            && root.InputHitTest(_button.TranslatePoint(point, root)) is Visual hit
            && (ReferenceEquals(hit, _button) || _button.IsAncestorOf(hit));
    }

    private const uint TME_LEAVE = 0x2, TME_NONCLIENT = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouse { public int Size; public uint Flags; public IntPtr Window; public uint HoverTime; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TrackMouseEvent(ref TrackMouse track);
}
