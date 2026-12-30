using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Halcyon.App.Controls;

public sealed record AeroDialogOptions
{
    public required string Heading { get; init; }
    public string? Origin { get; init; }
    public string Message { get; init; } = "";
    public string Icon { get; init; } = "IconGlobe";
    public string OkText { get; init; } = "OK";
    /// <summary>Null hides the Cancel button (alert).</summary>
    public string? CancelText { get; init; } = "Cancel";
    public bool ShowInput { get; init; }
    public string? InputDefault { get; init; }
    public bool ShowCredentials { get; init; }
    public string? CheckText { get; init; }
    public bool CheckDefault { get; init; }
    /// <summary>Place near the top of the owner (permission prompts) rather than centred.</summary>
    public bool NearTop { get; init; }
    /// <summary>Just a password box (no username), labelled with this text. Used by the password vault.</summary>
    public string? PasswordOnly { get; init; }
    /// <summary>With <see cref="PasswordOnly"/>: a second box to type it again (choosing a new password).</summary>
    public bool ConfirmPassword { get; init; }
    /// <summary>Cancel is the default (Enter) and focused button: for risky actions, like opening a downloaded program.</summary>
    public bool SafeDefault { get; init; }
    /// <summary>Runs on OK: return an error to show and keep the dialog open, or null to close it.</summary>
    public Func<AeroDialogResult, string?>? Validate { get; init; }
}

public sealed record AeroDialogResult(bool Ok, string Input, string User, string Password, bool Checked);

/// <summary>Halcyon's glass dialog: replaces the engine's alert/confirm/prompt, sign-in and permission prompts.</summary>
public partial class AeroDialog : Window
{
    private AeroDialog(AeroDialogOptions o)
    {
        InitializeComponent();
        HeadingText.Text = Title = o.Heading; // the title is what a screen reader says first
        OriginText.Text = o.Origin ?? "";
        OriginText.Visibility = string.IsNullOrEmpty(o.Origin) ? Visibility.Collapsed : Visibility.Visible;
        MessageText.Text = o.Message;
        MessageScroll.Visibility = string.IsNullOrEmpty(o.Message) ? Visibility.Collapsed : Visibility.Visible;
        IconPath.Data = (Geometry)FindResource(o.Icon);
        OkButton.Content = o.OkText;
        if (o.CancelText is null) CancelButton.Visibility = Visibility.Collapsed;
        else CancelButton.Content = o.CancelText;
        if (o.ShowInput) { InputBox.Visibility = Visibility.Visible; InputBox.Text = o.InputDefault ?? ""; }
        if (o.ShowCredentials) CredentialsPanel.Visibility = Visibility.Visible;
        if (o.PasswordOnly is not null)
        {
            CredentialsPanel.Visibility = Visibility.Visible;
            UserLabel.Visibility = UserBox.Visibility = Visibility.Collapsed;
            PasswordLabel.Text = o.PasswordOnly;
            PasswordLabel.Margin = new Thickness(4, 0, 0, 4);
            if (o.ConfirmPassword) ConfirmLabel.Visibility = ConfirmBox.Visibility = Visibility.Visible;
        }
        _validate = o.Validate;
        _confirm = o.ConfirmPassword;
        if (o.SafeDefault)
        {
            OkButton.IsDefault = false;
            CancelButton.IsDefault = true;
            (OkButton.Style, CancelButton.Style) = (CancelButton.Style, OkButton.Style); // the safe choice looks like the main one
        }
        if (o.CheckText is not null) { Check.Visibility = Visibility.Visible; Check.Content = o.CheckText; Check.IsChecked = o.CheckDefault; }

        Loaded += (_, _) =>
        {
            if (o.ShowInput) { InputBox.Focus(); InputBox.SelectAll(); }
            else if (o.PasswordOnly is not null) PasswordBox.Focus();
            else if (o.ShowCredentials) UserBox.Focus();
            else if (o.SafeDefault) CancelButton.Focus();
            else OkButton.Focus();
            Announce.Say(OkButton, string.Join(". ", new[] { o.Origin, o.Message }.Where(t => !string.IsNullOrWhiteSpace(t))), "dialog");
        };
    }

    public static AeroDialogResult Show(Window? owner, AeroDialogOptions o)
    {
        var dlg = new AeroDialog(o);
        if (owner is { IsLoaded: true })
        {
            dlg.Owner = owner;
            if (o.NearTop)
            {
                dlg.WindowStartupLocation = WindowStartupLocation.Manual;
                dlg.Left = owner.Left + (owner.ActualWidth - dlg.Width) / 2;
                dlg.Top = owner.Top + (owner.WindowState == WindowState.Maximized ? 90 : 80);
            }
            else dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var ok = dlg.ShowDialog() == true;
        var result = dlg.Result(ok);
        dlg.PasswordBox.Clear();
        dlg.ConfirmBox.Clear();
        return result;
    }

    private readonly Func<AeroDialogResult, string?>? _validate;
    private readonly bool _confirm;

    private AeroDialogResult Result(bool ok) => new(ok, InputBox.Text, UserBox.Text, PasswordBox.Password, Check.IsChecked == true);

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var error = _confirm && PasswordBox.Password != ConfirmBox.Password ? "The two passwords don't match."
            : _validate?.Invoke(Result(true));
        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            Announce.Say(PasswordBox, error, "dialog");
            PasswordBox.Focus();
            PasswordBox.SelectAll();
            return;
        }
        DialogResult = true;
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
