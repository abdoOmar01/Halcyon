using System.Windows;
using System.Windows.Input;

namespace Halcyon.App.Controls;

/// <summary>
/// Buttons the keyboard can reach, but that don't take the keyboard when you click them: a click on Reload leaves you typing
/// in the page, as it should.
/// </summary>
public static class KeyboardFocus
{
    public static readonly DependencyProperty OnlyProperty =
        DependencyProperty.RegisterAttached("Only", typeof(bool), typeof(KeyboardFocus), new PropertyMetadata(false, OnOnlyChanged));

    public static bool GetOnly(DependencyObject d) => (bool)d.GetValue(OnlyProperty);
    public static void SetOnly(DependencyObject d, bool value) => d.SetValue(OnlyProperty, value);

    private static void OnOnlyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.PreviewGotKeyboardFocus -= Refuse;
        if (e.NewValue is true) element.PreviewGotKeyboardFocus += Refuse;
    }

    private static void Refuse(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Something inside it (there isn't, today) may have the focus; and Narrator focuses buttons without the mouse.
        if (e.NewFocus == sender && Mouse.LeftButton == MouseButtonState.Pressed && ((UIElement)sender).IsMouseOver) e.Handled = true;
    }
}
