using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace Halcyon.App.Services;

/// <summary>
/// The web engine updates itself through Windows, but a running Halcyon stays on the version it started with. This notices
/// when a newer one is there, so the menu can offer a restart.
/// </summary>
internal static class EngineUpdate
{
    public static bool IsReady { get; private set; }
    public static event Action? Changed;

    /// <summary>A new environment is in use, at the start or after the engine stopped. It has the newest version.</summary>
    public static void Watch(CoreWebView2Environment env)
    {
        Set(false);
        env.NewBrowserVersionAvailable += (_, _) =>
        {
            if (env == AppServices.WebEnv) Set(true); // not from one that has been replaced since
        };
    }

    private static void Set(bool ready)
    {
        if (IsReady == ready) return;
        IsReady = ready;
        Changed?.Invoke();
    }

    /// <summary>
    /// The engine's main process, or null. It outlives Halcyon for a moment, and a Halcyon started in that moment would
    /// share it, old version and all.
    /// </summary>
    public static int? ProcessId()
    {
        try { return AppServices.WebEnv.GetProcessInfos().FirstOrDefault(p => p.Kind == CoreWebView2ProcessKind.Browser)?.ProcessId; }
        catch (Exception e) when (e is InvalidOperationException or COMException) { return null; }
    }
}
