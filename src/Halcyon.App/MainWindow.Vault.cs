using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Halcyon.App.Browser;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App;

/// <summary>The key button's flyout in the address bar: save the login a page just sent, or fill a saved one.</summary>
public partial class MainWindow
{
    private sealed record VaultRow(Login Login, string Name);

    private DateTime _vaultClosedAt, _vaultOpenedAt;

    /// <summary>The profile normal windows share, if one of this window's tabs has its engine running. Null for private windows.</summary>
    internal Microsoft.Web.WebView2.Core.CoreWebView2Profile? NormalProfile =>
        IsPrivate ? null : _vm.Tabs.Select(t => t.Core).FirstOrDefault(c => c is not null)?.Profile;

    private BrowserTab? _vaultTab;

    private void InitVault()
    {
        VaultService.LoginOffered += OnLoginOffered;
        VaultService.StateChanged += OnVaultStateChanged;
        Closed += (_, _) =>
        {
            VaultService.LoginOffered -= OnLoginOffered;
            VaultService.StateChanged -= OnVaultStateChanged;
        };
        System.ComponentModel.DependencyPropertyDescriptor
            .FromProperty(System.Windows.Controls.Primitives.Popup.IsOpenProperty, typeof(System.Windows.Controls.Primitives.Popup))
            .AddValueChanged(VaultPopup, (_, _) => { if (!VaultPopup.IsOpen) _vaultClosedAt = DateTime.UtcNow; });
        VaultPopup.Closed += (_, _) => { if (!VaultPopup.IsOpen) EmptyVaultPanel(); }; // once it has faded out
    }

    /// <summary>A closed panel holds on to nothing: the vault may lock before it's opened again.</summary>
    private void EmptyVaultPanel()
    {
        VaultList.ItemsSource = null;
        VaultShowPass.IsChecked = false;
        VaultUser.Text = VaultPass.Text = "";
    }

    /// <summary>
    /// The vault or Windows locked: drops the logins waiting to be saved. Not a password Halcyon made, which nobody else may know
    /// yet: losing it could shut the user out of a new account.
    /// </summary>
    internal void ForgetOffers()
    {
        foreach (var tab in _vm.Tabs)
            if (tab.PendingLogin is { Generated: false }) tab.PendingLogin = null;
    }

    private void OnLoginOffered(BrowserTab tab, bool open)
    {
        // Only pop up in front of the user if this is the tab they're looking at, in the window they're using.
        if (open && tab == _vm.SelectedTab && IsActive && !_vm.IsTabOverviewOpen) OpenVault();
    }

    private void OnVaultStateChanged()
    {
        if (VaultPopup.IsOpen) RefreshVaultPanel();
    }

    private void KeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (VaultPopup.IsOpen) { VaultPopup.IsOpen = false; return; }
        if ((DateTime.UtcNow - _vaultClosedAt).TotalMilliseconds < 400) return; // this click is the one that just closed it
        OpenVault();
    }

    private void OpenVault()
    {
        if (_vm.SelectedTab is not { IsInternal: false } tab) return;
        _vaultTab = tab;
        RefreshVaultPanel();
        SiteInfoPopup.IsOpen = false;
        // Right-aligned under the key button (the panel has an 8px margin on each side for its shadow).
        VaultPopup.HorizontalOffset = KeyButton.ActualWidth - VaultPanel.Width - 8;
        VaultPopup.IsOpen = true;
        _vaultOpenedAt = DateTime.UtcNow;
    }

    private void RefreshVaultPanel()
    {
        if (_vaultTab is not { } tab) return;
        if (tab.PendingLogin is { } offer)
        {
            VaultOffer.Visibility = Visibility.Visible;
            VaultFill.Visibility = Visibility.Collapsed;
            VaultHeading.Text = offer.IsUpdate ? "Update the saved password?" : "Save this password?";
            VaultHost.Text = offer.Host;
            System.Windows.Automation.AutomationProperties.SetName(VaultPanel, $"{VaultHeading.Text} {VaultHost.Text}");
            VaultUser.Text = offer.Username;
            VaultShowPass.IsChecked = false;
            VaultShowPass.Visibility = VaultService.Exists && !VaultService.IsUnlocked ? Visibility.Collapsed : Visibility.Visible;
            VaultPass.Text = Dots(offer.Password);
            VaultSaveButton.Content = offer.IsUpdate ? "Update" : "Save";
            VaultOfferNote.Text = !VaultService.Exists
                ? "Halcyon keeps passwords in an encrypted vault on this PC. Saving asks you to choose a master password first."
                : !VaultService.IsUnlocked ? "Your passwords are locked: saving asks for your master password." : "";
            VaultOfferNote.Visibility = VaultOfferNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        VaultOffer.Visibility = Visibility.Collapsed;
        VaultFill.Visibility = Visibility.Visible;
        VaultHeading.Text = "Passwords";
        VaultHost.Text = tab.Host;
        System.Windows.Automation.AutomationProperties.SetName(VaultPanel, $"{VaultHeading.Text} {VaultHost.Text}");
        var rows = new List<VaultRow>();
        if (!VaultService.Exists)
            VaultFillNote.Text = "Nothing saved yet. When you sign in to a site, Halcyon offers to keep the password in an encrypted vault on this PC.";
        else if (VaultService.Peek is not { } vault)
            VaultFillNote.Text = "Your passwords are locked.";
        else
        {
            rows = vault.Find(tab.Url).Select(l => new VaultRow(l, l.Username.Length > 0 ? l.Username : "(no username)")).ToList();
            VaultFillNote.Text = rows.Count == 0 ? "No saved passwords for this site." : "Click one to fill it in.";
        }
        VaultList.ItemsSource = rows;
        VaultUnlockButton.Visibility = VaultService.Exists && !VaultService.IsUnlocked ? Visibility.Visible : Visibility.Collapsed;
        VaultGenerateButton.Visibility = tab.HasNewPasswordField ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Dots(string password) => new('•', Math.Clamp(password.Length, 8, 16));

    private void VaultPopup_Opened(object? sender, EventArgs e)
    {
        var offer = VaultOffer.Visibility == Visibility.Visible;
        GiveKeyboard(VaultPanel, offer ? VaultUser : null);
        if (offer) VaultUser.SelectAll();
    }

    private void VaultPanel_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        VaultPopup.IsOpen = false;
        ReturnFromFlyout();
        e.Handled = true;
    }

    /// <summary>The page took focus (e.g. a click into it): close, unless the flyout only just opened by itself after a sign-in.</summary>
    private void CloseVaultForPageFocus()
    {
        if (VaultPopup.IsOpen && DateTime.UtcNow - _vaultOpenedAt > TimeSpan.FromSeconds(1.5)) VaultPopup.IsOpen = false;
    }

    private void VaultShowPass_Changed(object sender, RoutedEventArgs e)
    {
        if (_vaultTab?.PendingLogin is not { } offer) return;
        VaultPass.Text = VaultShowPass.IsChecked == true ? offer.Password : Dots(offer.Password);
    }

    private void VaultSave_Click(object sender, RoutedEventArgs e)
    {
        if (_vaultTab is not { } tab) return;
        var user = VaultUser.Text.Trim();
        VaultPopup.IsOpen = false; // the unlock dialog may come next
        VaultService.SaveOffer(tab, user, this);
        FocusContent();
    }

    private void VaultNever_Click(object sender, RoutedEventArgs e)
    {
        if (_vaultTab is not { } tab) return;
        VaultPopup.IsOpen = false;
        VaultService.NeverForOffer(tab, this);
        FocusContent();
    }

    private void VaultNotNow_Click(object sender, RoutedEventArgs e)
    {
        if (_vaultTab is { } tab) tab.PendingLogin = null;
        VaultPopup.IsOpen = false;
        FocusContent();
    }

    private async void VaultFillItem_Click(object sender, RoutedEventArgs e)
    {
        if (_vaultTab is not { } tab || (sender as FrameworkElement)?.DataContext is not VaultRow row) return;
        VaultPopup.IsOpen = false;
        FocusContent();
        await VaultService.FillAsync(tab, row.Login);
    }

    private void VaultUnlock_Click(object sender, RoutedEventArgs e)
    {
        VaultPopup.IsOpen = false;
        if (VaultService.EnsureUnlocked(this)) OpenVault();
    }

    private async void VaultGenerate_Click(object sender, RoutedEventArgs e)
    {
        if (_vaultTab is not { Core: { } core } tab) return;
        VaultPopup.IsOpen = false;
        FocusContent();
        var password = PasswordGenerator.Generate();
        if (await VaultService.FillGeneratedAsync(tab, password) && Vault.OriginOf(core.Source) is { } origin)
            // Waiting to be saved from now on, so it can't be lost; signing up updates it with the username.
            tab.PendingLogin = new LoginOffer(origin, "", password, IsUpdate: false, Generated: true);
    }

    private void VaultManage_Click(object sender, RoutedEventArgs e)
    {
        VaultPopup.IsOpen = false;
        _vm.OpenPageCommand.Execute("passwords");
    }
}
