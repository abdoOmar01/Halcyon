using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Controls;
using Halcyon.App.Services;

namespace Halcyon.App.Browser;

/// <summary>
/// Replaces the engine-drawn UI that pages trigger (dialogs, right-click menu, permission and sign-in prompts)
/// with Halcyon's own glass versions, so even those moments stay Frutiger Aero.
/// </summary>
internal static class WebUi
{
    /// <summary>The window showing this tab: dialogs belong to it (there can be several windows).</summary>
    private static Window? OwnerOf(BrowserTab tab) => (tab.View is { } v ? Window.GetWindow(v) : null) ?? Application.Current.MainWindow;

    private static string Origin(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.Host : "This page";

    // ---- alert / confirm / prompt / beforeunload --------------------------------------------

    public static void OnScriptDialog(BrowserTab tab, CoreWebView2ScriptDialogOpeningEventArgs e)
    {
        if (tab.DialogsBlocked) return; // auto-dismiss: alert closes, confirm/prompt answer "cancel"
        var deferral = e.GetDeferral();
        var showStopBox = ++tab.DialogCount >= 3;
        // Show after the event returns: no nested message loop inside a WebView2 callback.
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                tab.Owner?.Activate(tab); // like Chrome: a page asking a question comes to the front
                var origin = Origin(e.Uri);
                var stopText = showStopBox ? "Don't let this page show more dialogs" : null;
                AeroDialogResult r;
                switch (e.Kind)
                {
                    case CoreWebView2ScriptDialogKind.Alert:
                        r = AeroDialog.Show(OwnerOf(tab), new() { Heading = $"{origin} says", Message = e.Message, Icon = "IconInfo", CancelText = null, CheckText = stopText });
                        break;
                    case CoreWebView2ScriptDialogKind.Confirm:
                        r = AeroDialog.Show(OwnerOf(tab), new() { Heading = $"{origin} asks", Message = e.Message, Icon = "IconQuestion", CheckText = stopText });
                        if (r.Ok) e.Accept();
                        break;
                    case CoreWebView2ScriptDialogKind.Prompt:
                        r = AeroDialog.Show(OwnerOf(tab), new() { Heading = $"{origin} asks", Message = e.Message, Icon = "IconQuestion", ShowInput = true, InputDefault = e.DefaultText, CheckText = stopText });
                        if (r.Ok) { e.ResultText = r.Input; e.Accept(); }
                        break;
                    default: // BeforeUnload
                        r = AeroDialog.Show(OwnerOf(tab), new()
                        {
                            Heading = "Leave this page?", Origin = origin, Icon = "IconDoor",
                            Message = "Changes you made may not be saved.", OkText = "Leave", CancelText = "Stay",
                        });
                        if (r.Ok) e.Accept();
                        break;
                }
                if (r.Checked) tab.DialogsBlocked = true;
            }
            finally { deferral.Complete(); }
        });
    }

    // ---- HTTP sign-in --------------------------------------------------------------------

    public static void OnBasicAuth(BrowserTab tab, CoreWebView2BasicAuthenticationRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var secure = e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                var r = AeroDialog.Show(OwnerOf(tab), new()
                {
                    Heading = "Sign in", Origin = Origin(e.Uri), Icon = "IconKey", OkText = "Sign in", ShowCredentials = true,
                    Message = $"{Origin(e.Uri)} needs a username and password."
                              + (Realm(e.Challenge) is { } realm ? $"\nIt says: “{realm}”" : "")
                              + (secure ? "" : "\nYour connection to this site isn't private."),
                });
                if (r.Ok) { e.Response.UserName = r.User; e.Response.Password = r.Password; }
                else e.Cancel = true;
            }
            finally { deferral.Complete(); }
        });
    }

    /// <summary>Pulls the human-readable realm out of a challenge like <c>Basic realm="Members"</c>.</summary>
    private static string? Realm(string? challenge)
    {
        var m = System.Text.RegularExpressions.Regex.Match(challenge ?? "", "realm=\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : null;
    }

    // ---- Permissions -----------------------------------------------------------------------

    private static (string Text, string Icon)? Describe(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => ("use your camera", "IconCamera"),
        CoreWebView2PermissionKind.Microphone => ("use your microphone", "IconMic"),
        CoreWebView2PermissionKind.Geolocation => ("know your location", "IconPin"),
        CoreWebView2PermissionKind.Notifications => ("show notifications", "IconBell"),
        CoreWebView2PermissionKind.ClipboardRead => ("see text and images you copy", "IconInfo"),
        CoreWebView2PermissionKind.OtherSensors => ("use motion and light sensors", "IconInfo"),
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => ("download multiple files", "IconDownload"),
        CoreWebView2PermissionKind.FileReadWrite => ("edit files on your computer", "IconFolder"),
        CoreWebView2PermissionKind.LocalFonts => ("use the fonts on your computer", "IconInfo"),
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages => ("control your MIDI devices", "IconInfo"),
        CoreWebView2PermissionKind.WindowManagement => ("manage windows on your displays", "IconInfo"),
        _ => null, // let the engine decide for anything we don't know how to explain
    };

    public static string Name(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => "Camera",
        CoreWebView2PermissionKind.Microphone => "Microphone",
        CoreWebView2PermissionKind.Geolocation => "Location",
        CoreWebView2PermissionKind.Notifications => "Notifications",
        CoreWebView2PermissionKind.ClipboardRead => "Clipboard",
        CoreWebView2PermissionKind.OtherSensors => "Sensors",
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => "Multiple downloads",
        CoreWebView2PermissionKind.FileReadWrite => "File editing",
        CoreWebView2PermissionKind.LocalFonts => "Local fonts",
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages => "MIDI devices",
        CoreWebView2PermissionKind.WindowManagement => "Window management",
        CoreWebView2PermissionKind.Autoplay => "Autoplay",
        _ => kind.ToString(),
    };

    public static void OnPermission(BrowserTab tab, CoreWebView2PermissionRequestedEventArgs e)
    {
        // Notification prompts are off unless you turn them on in Settings: turned down without asking, and not
        // remembered, so turning prompts on later lets the site ask again. (Sites you already allowed keep working.)
        if (e.PermissionKind == CoreWebView2PermissionKind.Notifications && !AppServices.Settings.Current.NotificationPrompts)
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.SavesInProfile = false;
            e.Handled = true;
            return;
        }
        if (Describe(e.PermissionKind) is not { } what) return;
        var deferral = e.GetDeferral();
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var r = AeroDialog.Show(OwnerOf(tab), new()
                {
                    Heading = $"{Origin(e.Uri)} wants to {what.Text}", Icon = what.Icon, NearTop = true,
                    OkText = "Allow", CancelText = "Block", CheckText = "Remember for this site", CheckDefault = true,
                });
                e.State = r.Ok ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                e.SavesInProfile = r.Checked;
                e.Handled = true;
            }
            finally { deferral.Complete(); }
        });
    }

    // ---- Right-click menu ------------------------------------------------------------------

    public static void OnContextMenu(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (tab.View is not { } view) return;
        var deferral = e.GetDeferral();
        e.Handled = true;
        var target = e.ContextMenuTarget;

        // Location is in physical pixels relative to the WebView; WPF offsets are in DIPs.
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(view).DpiScaleX;
        var menu = new ContextMenu
        {
            PlacementTarget = view,
            Placement = PlacementMode.Relative,
            HorizontalOffset = e.Location.X / scale,
            VerticalOffset = e.Location.Y / scale,
        };
        var done = false;
        void Finish()
        {
            if (done) return;
            done = true;
            deferral.Complete();
        }

        // Halcyon's own first: links open as background tabs.
        if (target.HasLinkUri && target.LinkUri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            var link = target.LinkUri;
            menu.Items.Add(Item("Open link in new _tab", () => tab.Owner?.OpenTab(link, background: true), "IconPlus"));
        }

        foreach (var item in e.MenuItems)
        {
            if (item.Name is "openLinkInNewWindow" or "openLinkInNewTab") continue; // replaced above
            if (Build(item, id => e.SelectedCommandId = id) is { } built) menu.Items.Add(built);
        }
        TrimSeparators(menu.Items);

        menu.Closed += (_, _) => Finish();
        menu.IsOpen = true;
        if (!menu.IsOpen) Finish(); // e.g. nothing to show
    }

    private static MenuItem Item(string header, Action run, string? icon = null)
    {
        var mi = new MenuItem { Header = header, Icon = MenuIcon(icon) };
        mi.Click += (_, _) => run();
        return mi;
    }

    private static object? Build(CoreWebView2ContextMenuItem item, Action<int> select)
    {
        if (item.Kind == CoreWebView2ContextMenuItemKind.Separator) return new Separator();
        var mi = new MenuItem
        {
            Header = AccessKeys(item.Label),
            IsEnabled = item.IsEnabled,
            InputGestureText = item.ShortcutKeyDescription ?? "",
            IsChecked = item.Kind is CoreWebView2ContextMenuItemKind.CheckBox or CoreWebView2ContextMenuItemKind.Radio && item.IsChecked,
        };
        // Check and radio items show their mark in the icon column instead.
        if (item.Kind is not (CoreWebView2ContextMenuItemKind.CheckBox or CoreWebView2ContextMenuItemKind.Radio))
            mi.Icon = MenuIcon(IconFor(item.Name));
        if (MenuLog is not null) System.IO.File.AppendAllText(MenuLog, $"{item.Name}\t{item.Kind}\t{item.Label}\n");
        if (item.Kind == CoreWebView2ContextMenuItemKind.Submenu)
        {
            foreach (var child in item.Children)
                if (Build(child, select) is { } c) mi.Items.Add(c);
            TrimSeparators(mi.Items);
            if (mi.Items.Count == 0) return null;
        }
        else
        {
            var id = item.CommandId;
            mi.Click += (_, _) => select(id);
        }
        return mi;
    }

    /// <summary>Set HALCYON_MENU_LOG to a file path to log the engine's menu item names (to extend <see cref="IconFor"/>).</summary>
    private static readonly string? MenuLog = Environment.GetEnvironmentVariable("HALCYON_MENU_LOG");

    /// <summary>The glyph for an engine menu item, by its stable name (labels are localized). Null: no icon.</summary>
    private static string? IconFor(string name) => name switch
    {
        "back" => "IconBack",
        "forward" => "IconForward",
        "reload" => "IconReload",
        "saveAs" or "saveLinkAs" or "saveImageAs" or "saveMediaAs" => "IconSave",
        "print" => "IconPrint",
        "cut" => "IconCut",
        "copy" or "copyImageLocation" or "copyMediaLocation" => "IconCopy",
        "paste" or "pasteAndMatchStyle" => "IconPaste",
        "selectAll" => "IconSelectAll",
        "copyLinkLocation" or "copyLinkToHighlight" => "IconLink",
        "copyImage" or "copyVideoFrame" => "IconImage",
        "openImageInNewWindow" or "openMediaInNewWindow" => "IconOpenExternal",
        "inspectElement" or "viewPageSource" => "IconCode",
        "emoji" => "IconEmoji",
        "share" => "IconShare",
        "createQrCode" => "IconShare",
        "undo" => "IconBack",
        "redo" => "IconForward",
        _ => null,
    };

    private static System.Windows.Shapes.Path? MenuIcon(string? key) =>
        key is not null && Application.Current.TryFindResource(key) is System.Windows.Media.Geometry g
            ? new System.Windows.Shapes.Path { Data = g, Style = (Style)Application.Current.FindResource("MenuIconPath") }
            : null;

    /// <summary>Engine labels use '&amp;' for access keys; WPF uses '_'.</summary>
    private static string AccessKeys(string label) =>
        label.Replace("_", "__").Replace("&&", "\u0001").Replace("&", "_").Replace("\u0001", "&");

    private static void TrimSeparators(ItemCollection items)
    {
        for (var i = items.Count - 1; i >= 0; i--)
        {
            var isSep = items[i] is Separator;
            var prevSep = i == 0 || items[i - 1] is Separator;
            if (isSep && (prevSep || i == items.Count - 1)) items.RemoveAt(i);
        }
        while (items.Count > 0 && items[0] is Separator) items.RemoveAt(0);
    }
}
