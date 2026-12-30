using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace Halcyon.App.Controls;

/// <summary>Has a screen reader say something that changed on screen without the keyboard going there.</summary>
internal static class Announce
{
    /// <summary>Set HALCYON_ANNOUNCE_LOG to a file path to log what would be said (testing without a screen reader).</summary>
    private static readonly string? Log = Environment.GetEnvironmentVariable("HALCYON_ANNOUNCE_LOG");

    /// <param name="about">What kind of thing it is: a newer one replaces one of the same kind that hasn't been said yet.</param>
    public static void Say(UIElement from, string text, string about)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (Log is { Length: > 0 })
        {
            try { File.AppendAllText(Log, $"{about}\t{text}{Environment.NewLine}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        UIElementAutomationPeer.CreatePeerForElement(from)?.RaiseNotificationEvent(
            AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, text, "Halcyon." + about);
    }
}
