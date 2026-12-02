namespace Halcyon.Core;

/// <summary>Files that run code when opened. Halcyon asks before opening one, since SmartScreen is off.</summary>
public static class DownloadSafety
{
    private static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller", ".com", ".scr", ".pif", ".cpl",
        ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".jar", ".lnk", ".url",
        ".reg", ".msc", ".application", ".gadget", ".inf", ".dll", ".sys", ".iso", ".img", ".vhd", ".vhdx",
    };

    public static bool IsRunnable(string path) => Runnable.Contains(Path.GetExtension(path));
}
