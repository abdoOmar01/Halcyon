using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Halcyon.Core;
using Microsoft.Win32;
using Velopack.Locators;

namespace Halcyon.App.Services;

/// <summary>
/// Tells Windows that an installed Halcyon can open web links and pages, so it can be picked under Default apps. Windows
/// only lets you make that choice yourself, in its own Settings. For this user only, and only in keys of our own, which
/// uninstalling removes. A zip copy isn't registered: nothing would clean up after it once its folder is deleted.
/// </summary>
internal static partial class DefaultBrowser
{
    private const string Classes = @"Software\Classes\", Clients = @"Software\Clients\StartMenuInternet\", Apps = @"Software\RegisteredApplications";
    private const string PublicId = "HalcyonBrowser";

    /// <summary>The installer's id (PACK_ID in release.yml), or null for a copy that wasn't installed.</summary>
    private static string? InstallId =>
        VelopackLocator.IsCurrentSet && VelopackLocator.Current is { CurrentlyInstalledVersion: not null, IsPortable: false, AppId: { Length: > 0 } id } ? id : null;

    /// <summary>What Windows calls it. A test build with another id gets names of its own, and never takes the real one's place.</summary>
    private static string NameFor(string id) => id == PublicId ? "Halcyon" : id;
    private static string TypeFor(string id) => NameFor(id) + "HTML";

    public static bool CanRegister => InstallId is not null;

    /// <summary>Both kinds of web address open in this Halcyon.</summary>
    public static bool IsDefault => InstallId is { } id && Current("https") == TypeFor(id) && Current("http") == TypeFor(id);

    /// <summary>Adds Halcyon to the browsers Windows offers. Doing it again repairs it. Changes no default.</summary>
    public static void Register()
    {
        if (InstallId is not { } id || Environment.ProcessPath is not { } exe) return;
        string name = NameFor(id), type = TypeFor(id), icon = $"\"{exe}\",0", client = Clients + name;
        const string about = "A web browser with a Frutiger Aero look and no AI.";
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Classes + type))
            {
                k.SetValue("", name + " web page");
                k.SetValue("URL Protocol", "");
                Set(k, "DefaultIcon", "", icon);
                Set(k, "Application", "ApplicationName", name);
                Set(k, "Application", "ApplicationDescription", about);
                Set(k, "Application", "ApplicationIcon", icon);
                Set(k, @"shell\open\command", "", $"\"{exe}\" {LinkArgument.Option} \"%1\"");
            }
            using (var k = Registry.CurrentUser.CreateSubKey(client))
            {
                k.SetValue("", name);
                Set(k, "DefaultIcon", "", icon);
                Set(k, @"shell\open\command", "", $"\"{exe}\"");
                Set(k, "Capabilities", "ApplicationName", name);
                Set(k, "Capabilities", "ApplicationDescription", about);
                Set(k, "Capabilities", "ApplicationIcon", icon);
                Set(k, @"Capabilities\Startmenu", "StartMenuInternet", name);
                foreach (var scheme in (string[])["http", "https"]) Set(k, @"Capabilities\URLAssociations", scheme, type);
                foreach (var ext in (string[])[".htm", ".html"]) Set(k, @"Capabilities\FileAssociations", ext, type);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(Apps)) k.SetValue(name, client + @"\Capabilities");
            TellWindows();
        }
        // Halcyon works without it, and Settings → Make default tries again.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    /// <summary>Uninstalling: takes back exactly what <see cref="Register"/> added.</summary>
    public static void Unregister()
    {
        if (InstallId is not { } id) return;
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Apps, writable: true)) k?.DeleteValue(NameFor(id), throwOnMissingValue: false);
            Registry.CurrentUser.DeleteSubKeyTree(Clients + NameFor(id), throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(Classes + TypeFor(id), throwOnMissingSubKey: false);
            TellWindows();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    /// <summary>Opens Halcyon's own page under Windows Settings → Default apps (the whole list, on older Windows).</summary>
    public static void OpenWindowsSettings()
    {
        if (InstallId is not { } id) return;
        Register();
        Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(NameFor(id))) { UseShellExecute = true });
    }

    private static void Set(RegistryKey parent, string subKey, string name, string value)
    {
        using var k = parent.CreateSubKey(subKey);
        k.SetValue(name, value);
    }

    // ---- Windows ----------------------------------------------------------------------------------

    /// <summary>The program type that opens a kind of address now, or null.</summary>
    private static string? Current(string scheme)
    {
        object? o = null;
        try
        {
            o = new ApplicationAssociationRegistration();
            return ((IApplicationAssociationRegistration)o).QueryCurrentDefault(scheme, UrlProtocol, Effective, out var type) == 0 ? type : null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return null; }
        finally { if (o is not null) Marshal.ReleaseComObject(o); }
    }

    private const int UrlProtocol = 1, Effective = 1; // AT_URLPROTOCOL, AL_EFFECTIVE

    [ComImport, Guid("591209c7-767b-42b2-9fba-44ee4615f2c7")]
    private class ApplicationAssociationRegistration;

    /// <summary>Only the first method: the rest no longer do anything since Windows 8.</summary>
    [ComImport, Guid("4e530b0a-e611-4c77-a3ac-9031d022281b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationAssociationRegistration
    {
        [PreserveSig]
        int QueryCurrentDefault([MarshalAs(UnmanagedType.LPWStr)] string query, int type, int level,
            [MarshalAs(UnmanagedType.LPWStr)] out string? association);
    }

    private static void TellWindows() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0x1000 /* SHCNF_FLUSH */, 0, 0);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
