using Halcyon.App.Browser;

namespace Halcyon.App;

/// <summary>Getting this window going again after the web engine stopped (see WindowManager.EngineExited).</summary>
public partial class MainWindow
{
    /// <summary>Takes down every view. The tabs stay, with their addresses and history.</summary>
    internal void DropEngine()
    {
        CloseFind();
        SiteInfoPopup.IsOpen = false;
        SetFullScreen(false);
        if (_spare is { } spare)
        {
            _spare = null;
            WebHost.Children.Remove(spare.View);
            BrowserTab.DisposeDead(spare.View);
        }
        foreach (var tab in _vm.Tabs)
        {
            if (tab.LoseEngine() is not { } view) continue;
            WebHost.Children.Remove(view);
            BrowserTab.DisposeDead(view);
        }
    }

    /// <summary>Loads the tab you're on; the others load when you go to them, as after a restart.</summary>
    internal async Task RestartEngineAsync()
    {
        if (!_closed && _vm.SelectedTab is { View: null } tab) await AttachViewAsync(tab, true);
    }
}
