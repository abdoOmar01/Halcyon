using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Halcyon.App.Controls;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var b = value is true;
        if (value is int i) b = i != 0;
        else if (value is string s) b = s.Length > 0;
        else if (value is not bool) b = value is not null;
        return b ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility.Visible ^ Invert;
}

/// <summary>Turns a width into a left margin, to place an element right after another (e.g. "+" after the tabs).</summary>
public sealed class LeftMarginConverter : IValueConverter
{
    public double Extra { get; set; }
    public double Top { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new Thickness((value is double d ? d : 0) + Extra, Top, 0, 0);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Freezable in resources inherits the DataContext, so templates and context menus can reach the view model.</summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new BindingProxy();
}

/// <summary>Picks the first letter of a site's title/host for letter tiles.</summary>
public sealed class InitialConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var s = value as string ?? "";
        if (Uri.TryCreate(s, UriKind.Absolute, out var u)) s = u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
        return s.Length > 0 ? char.ToUpperInvariant(s[0]).ToString() : "•";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
