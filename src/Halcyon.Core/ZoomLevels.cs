namespace Halcyon.Core;

/// <summary>Page zoom in percent: the steps it takes, and which site a level is remembered for.</summary>
public static class ZoomLevels
{
    public const int Normal = 100;
    /// <summary>The same steps the engine takes with Ctrl+wheel.</summary>
    private static readonly int[] Steps = [25, 33, 50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300, 400, 500];

    public static int Next(int current, bool larger) =>
        larger ? Steps.FirstOrDefault(s => s > current, Steps[^1]) : Steps.LastOrDefault(s => s < current, Steps[0]);

    /// <summary>A level from the settings file or a backup, which could say anything.</summary>
    public static int Clamp(int percent) => Math.Clamp(percent, Steps[0], Steps[^1]);

    /// <summary>The site a page belongs to, with or without www; null for pages whose zoom isn't remembered (Halcyon's own, local files).</summary>
    public static string? SiteOf(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0) return null;
        var host = HttpsOnly.HostKey(u.Host);
        return host.StartsWith("www.", StringComparison.Ordinal) && host.Length > 4 ? host[4..] : host;
    }
}
