using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Halcyon.App.Services;
using Halcyon.Core;
using Microsoft.Web.WebView2.Core;

namespace Halcyon.App.Browser;

public sealed record SitePermission(CoreWebView2PermissionKind Kind, string Name, bool Allowed)
{
    public string State => Allowed ? "Allowed" : "Blocked";
}

/// <summary>
/// What the padlock flyout shows for the current page: the connection, this site's permissions and cookies,
/// and buttons to reset them. Built fresh each time the flyout opens.
/// </summary>
public sealed partial class SiteInfo : ObservableObject
{
    private readonly BrowserTab _tab;
    private readonly string _origin;

    public string Host { get; }
    public bool IsInternal { get; }
    public bool IsSecure { get; }
    public string Headline { get; }
    public string Detail { get; }
    /// <summary>The flyout's name for screen readers: what it says at the top.</summary>
    public string Label => $"{Host}. {Headline}. {Detail}";
    public string? Certificate { get; }
    public bool HasCertificate => Certificate is not null;
    /// <summary>Lock (secure), open lock (not secure), or orb (a Halcyon page): picks the header glyph.</summary>
    public string Kind => IsInternal ? "internal" : IsSecure ? "secure" : "insecure";
    public bool IsWebsite => !IsInternal;

    public ObservableCollection<SitePermission> Permissions { get; } = [];
    [ObservableProperty] public partial bool HasPermissions { get; set; }
    [ObservableProperty] public partial string CookieText { get; set; } = "Checking cookies…";
    [ObservableProperty] public partial string ClearText { get; set; } = "Clear site data";
    [ObservableProperty] public partial bool CanClear { get; set; } = true;

    private SiteInfo(BrowserTab tab)
    {
        _tab = tab;
        IsInternal = tab.IsInternal;
        var uri = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? u : null;
        Host = IsInternal ? "Halcyon" : uri?.Host is { Length: > 0 } h ? h : tab.DisplayUrl;
        _origin = uri is null ? "" : uri.GetLeftPart(UriPartial.Authority);

        var sec = tab.Security;
        IsSecure = !IsInternal && uri?.Scheme == Uri.UriSchemeHttps && sec?.State is not ("insecure" or "insecure-broken") && sec?.CertificateError != true;
        if (IsInternal)
        {
            Headline = "This is a Halcyon page";
            Detail = "It's part of the browser and runs on your PC.";
        }
        else if (IsSecure)
        {
            Headline = "Connection is secure";
            Detail = "What you send to this site, like passwords or card numbers, is encrypted on the way.";
        }
        else if (uri?.Scheme == Uri.UriSchemeFile)
        {
            Headline = "This is a file on your PC";
            Detail = "Nothing is sent over the internet.";
        }
        else
        {
            Headline = "Connection is not secure";
            Detail = "Don't enter passwords or payment details here: others on the network could see them.";
        }

        if (IsSecure && sec?.Subject is { } subject)
        {
            var lines = new List<string> { $"Issued to {subject}" };
            if (sec.Issuer is { } issuer) lines.Add($"by {issuer}");
            if (sec.ValidTo is { } until) lines.Add($"Valid until {until.ToString("d MMMM yyyy", CultureInfo.CurrentCulture)}");
            if (sec.Protocol is { } protocol) lines.Add($"Protocol: {protocol}");
            Certificate = string.Join("\n", lines);
        }
    }

    internal static SiteInfo Create(BrowserTab tab)
    {
        var info = new SiteInfo(tab);
        if (info.IsWebsite) _ = info.LoadAsync();
        return info;
    }

    private async Task LoadAsync()
    {
        var core = _tab.Core;
        if (core is null || _origin.Length == 0) { CookieText = "No cookies"; return; }
        try
        {
            var settings = await core.Profile.GetNonDefaultPermissionSettingsAsync();
            foreach (var p in settings.Where(p => SameOrigin(p.PermissionOrigin, _origin)).OrderBy(p => WebUi.Name(p.PermissionKind)))
                Permissions.Add(new SitePermission(p.PermissionKind, WebUi.Name(p.PermissionKind), p.PermissionState == CoreWebView2PermissionState.Allow));
            HasPermissions = Permissions.Count > 0;

            var cookies = await core.CookieManager.GetCookiesAsync(_tab.Url);
            CookieText = cookies.Count switch { 0 => "No cookies", 1 => "1 cookie in use", var n => $"{n} cookies in use" };
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            CookieText = "Cookies unavailable";
        }
    }

    private static bool SameOrigin(string a, string b) =>
        string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private async Task ResetPermission(SitePermission? p)
    {
        if (p is null || _tab.Core is not { } core) return;
        await core.Profile.SetPermissionStateAsync(p.Kind, _origin, CoreWebView2PermissionState.Default);
        Permissions.Remove(p);
        HasPermissions = Permissions.Count > 0;
    }

    /// <summary>Cookies, storage, cache and service workers of this origin, then a reload.</summary>
    [RelayCommand]
    private async Task ClearData()
    {
        if (_tab.Core is not { } core || _origin.Length == 0) return;
        CanClear = false;
        try
        {
            foreach (var c in await core.CookieManager.GetCookiesAsync(_tab.Url)) core.CookieManager.DeleteCookie(c);
            var args = JsonSerializer.Serialize(new { origin = _origin, storageTypes = "all" });
            await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", args);
            ClearText = "Site data cleared";
            CookieText = "No cookies";
            core.Reload();
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            ClearText = "Couldn't clear site data";
            CanClear = true;
        }
    }
}
