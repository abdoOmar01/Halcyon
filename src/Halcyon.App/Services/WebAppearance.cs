using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Halcyon.App.Services;

/// <summary>
/// How websites look inside Halcyon without touching their design:
/// - light/dark preference (prefers-color-scheme) follows the Halcyon theme, or Windows;
/// - "Aero touches": glossy scrollbars, accent-colored form controls and selection, as a fallback only.
/// The touches live in a CSS cascade layer, and unlayered site CSS always beats layered CSS,
/// so any site that styles these things itself keeps its own look. With a Windows contrast theme there are none.
/// </summary>
internal static class WebAppearance
{
    public static CoreWebView2PreferredColorScheme ColorScheme =>
        AppServices.Settings.Current.ColorScheme == "system"
            ? CoreWebView2PreferredColorScheme.Auto
            : ThemeManager.IsDark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;

    public static string Css()
    {
        if (!AppServices.Settings.Current.AeroWebTouches) return "";
        var accent = ThemeManager.Css("AccentColor");
        var glow = ThemeManager.Css("GlowColor");
        var orb = ThemeManager.CssStops("OrbBrush"); // light, mid, dark
        var (light, mid, dark) = (orb[0], orb[^2], orb[^1]);
        return $$"""
            @media (forced-colors: none) { @layer halcyon-aero {
              :where(:root) { accent-color: {{accent}}; }
              ::selection { background-color: color-mix(in srgb, {{glow}} 45%, transparent); }

              ::-webkit-scrollbar { width: 14px; height: 14px; background: transparent; }
              ::-webkit-scrollbar-track {
                background: linear-gradient(90deg, rgba(0,0,0,.07), rgba(255,255,255,.10) 60%, rgba(0,0,0,.04));
                border-radius: 7px;
              }
              ::-webkit-scrollbar-track:horizontal {
                background: linear-gradient(180deg, rgba(0,0,0,.07), rgba(255,255,255,.10) 60%, rgba(0,0,0,.04));
              }
              ::-webkit-scrollbar-thumb {
                border: 3px solid transparent; border-radius: 8px; background-clip: padding-box;
                background-image:
                  linear-gradient(90deg, rgba(255,255,255,.75) 0%, rgba(255,255,255,.35) 46%, rgba(255,255,255,0) 50%),
                  linear-gradient(90deg, {{light}} 0%, {{mid}} 55%, {{dark}} 100%);
              }
              ::-webkit-scrollbar-thumb:horizontal {
                background-image:
                  linear-gradient(180deg, rgba(255,255,255,.75) 0%, rgba(255,255,255,.35) 46%, rgba(255,255,255,0) 50%),
                  linear-gradient(180deg, {{light}} 0%, {{mid}} 55%, {{dark}} 100%);
              }
              ::-webkit-scrollbar-thumb:hover { border-width: 2px; }
              ::-webkit-scrollbar-thumb:active { filter: brightness(.9); }
              ::-webkit-scrollbar-corner { background: transparent; }
            } }
            """;
    }

    /// <summary>
    /// Document-start script that adopts (or updates) the touches stylesheet. Safe to run again on a live page.
    /// Skips internal pages, which are styled by aero.css already.
    /// </summary>
    public static string Script() => $$"""
        (() => {
          if (!/^https?:$/.test(location.protocol)) return;
          try {
            const key = Symbol.for('halcyon.aero');
            const sheet = document[key] || (document[key] = new CSSStyleSheet());
            sheet.replaceSync({{JsonSerializer.Serialize(Css())}});
            const add = () => { if (!document.adoptedStyleSheets.includes(sheet)) document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet]; };
            add();
            if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', add, { once: true });
          } catch {}
        })();
        """;
}
