using System.Windows;
using System.Windows.Interop;
using Halcyon.App.Browser;
using Halcyon.App.Interop;

namespace Halcyon.App.Controls;

/// <summary>The page's picture and title, following the mouse while its tab is out of any window. A window, because WPF can't draw over web pages.</summary>
public partial class DragCard : Window
{
    private readonly IntPtr _hwnd;

    internal DragCard(BrowserTab tab)
    {
        InitializeComponent();
        // Private tabs keep their window's violet.
        if (tab.IsPrivate) Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Private.xaml") });
        DataContext = tab;
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Desktop.MakeClickThrough(_hwnd);
    }

    /// <summary>Beside the pointer, so you can see where you're dropping.</summary>
    /// <param name="refusal">Why the tab can't go where the pointer is; null if it can.</param>
    internal void Follow(Point screen, string? refusal)
    {
        RefusalText.Text = refusal ?? "";
        Refusal.Visibility = refusal is null ? Visibility.Collapsed : Visibility.Visible;
        Desktop.MoveTo(_hwnd, screen.X + 2, screen.Y + 4);
        if (!IsVisible) Show();
    }
}
