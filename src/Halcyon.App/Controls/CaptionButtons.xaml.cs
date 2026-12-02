using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Halcyon.App.Controls;

/// <summary>Minimize / maximize-restore / close for the window it sits in. Used in the title bar and, in the
/// compact layout, at the end of the single top bar.</summary>
public partial class CaptionButtons : UserControl
{
    private Window? _window;

    public CaptionButtons()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window is null) return;
            _window.StateChanged -= OnStateChanged;
            _window.StateChanged += OnStateChanged;
            OnStateChanged(null, EventArgs.Empty);
        };
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var maximized = _window?.WindowState == WindowState.Maximized;
        MaxGlyph.Data = (Geometry)FindResource(maximized ? "CapRestore" : "CapMax");
        MaxButton.ToolTip = maximized ? "Restore" : "Maximize";
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        if (_window is not null) _window.WindowState = WindowState.Minimized;
    }

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (_window is not null)
            _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => _window?.Close();
}
