namespace Halcyon.Core;

/// <summary>One back/forward entry of a tab.</summary>
public sealed record NavEntry(string Url, string Title);

/// <summary>What a Back/Forward request should do.</summary>
public abstract record NavStep
{
    /// <summary>The browser's own history has it: call its GoBack/GoForward (keeps scroll and page state).</summary>
    public sealed record Native : NavStep;
    /// <summary>Only Halcyon remembers it (e.g. after a restart): load this URL, then trim the browser's list to it.</summary>
    public sealed record Load(NavEntry Entry) : NavStep;
    public sealed record Nothing : NavStep;
}

/// <summary>
/// A tab's back/forward history, kept by Halcyon so it survives restarts (WebView2 can't restore history).
///
/// The full list is <c>back ++ native ++ forward</c>: <c>native</c> mirrors the browser's real history
/// (read from it after every change); <c>back</c>/<c>forward</c> are remembered entries the browser doesn't
/// have (restored from the last session, or set aside when we step past the browser's list). Steps inside
/// <c>native</c> use the browser's own Back/Forward; steps outside load the remembered URL and then reset the
/// browser's history to that single page, so the two views can never disagree.
/// </summary>
public sealed class TabHistory
{
    private readonly List<NavEntry> _back = [];
    private List<NavEntry> _native = [];
    private int _nativeIndex = -1;
    private readonly List<NavEntry> _forward = [];
    /// <summary>The page being loaded while <see cref="AwaitingLoad"/> (a restored tab not opened yet, or a Load step).</summary>
    private NavEntry? _pending;

    /// <summary>True while a <see cref="NavStep.Load"/> (or a session restore) is in flight: browser snapshots are
    /// ignored until <see cref="CompleteLoad"/> reports the browser's history after it was reset.</summary>
    public bool AwaitingLoad { get; private set; }

    private IEnumerable<NavEntry> Middle => _native.Count > 0 ? _native : _pending is null ? [] : [_pending];
    public IReadOnlyList<NavEntry> Entries => [.. _back, .. Middle, .. _forward];
    public int Index => _nativeIndex >= 0 ? _back.Count + _nativeIndex : _back.Count;
    public NavEntry? Current => _nativeIndex >= 0 && _nativeIndex < _native.Count ? _native[_nativeIndex] : _pending;

    public bool CanGoBack => _nativeIndex > 0 || _back.Count > 0;
    public bool CanGoForward => (_nativeIndex >= 0 && _nativeIndex < _native.Count - 1) || _forward.Count > 0;

    /// <summary>Restores a saved history. The tab must then load <c>entries[index]</c>; after it does,
    /// reset the browser's history and call <see cref="CompleteLoad"/>.</summary>
    public NavEntry? Restore(IReadOnlyList<NavEntry> entries, int index)
    {
        _back.Clear(); _forward.Clear(); _native = []; _nativeIndex = -1; _pending = null;
        if (entries.Count == 0) return null;
        index = Math.Clamp(index, 0, entries.Count - 1);
        _back.AddRange(entries.Take(index));
        _forward.AddRange(entries.Skip(index + 1));
        _pending = entries[index];
        AwaitingLoad = true;
        return _pending;
    }

    /// <summary>The browser's history changed (navigation, back/forward, pushState, title…).</summary>
    public void OnBrowserHistory(IReadOnlyList<NavEntry> entries, int currentIndex)
    {
        if (AwaitingLoad) return; // a Load is in flight; CompleteLoad takes the post-reset snapshot
        if (entries.Count == 0) return;
        currentIndex = Math.Clamp(currentIndex, 0, entries.Count - 1);

        // A brand-new entry at the end (link, typed URL, pushState) truncates the forward history, as in any browser.
        var grew = entries.Count > _native.Count;
        var lastChanged = _native.Count > 0 && entries[^1].Url != _native[^1].Url;
        if (currentIndex == entries.Count - 1 && (grew || lastChanged)) _forward.Clear();

        _native = [.. entries];
        _nativeIndex = currentIndex;
    }

    /// <summary>The Load finished and the browser's history was reset to the loaded page.</summary>
    public void CompleteLoad(IReadOnlyList<NavEntry> entries, int currentIndex)
    {
        AwaitingLoad = false;
        if (entries.Count == 0 && _pending is not null) entries = [_pending]; // browser gave nothing back: keep the page we loaded
        _pending = null;
        _native = [.. entries];
        _nativeIndex = entries.Count == 0 ? -1 : Math.Clamp(currentIndex, 0, entries.Count - 1);
    }

    public NavStep Back()
    {
        if (_nativeIndex > 0) return new NavStep.Native();
        if (_back.Count == 0) return new NavStep.Nothing();
        var target = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        // Everything the browser holds now sits ahead of the target.
        _forward.InsertRange(0, Middle.ToList());
        _native = []; _nativeIndex = -1;
        _pending = target;
        AwaitingLoad = true;
        return new NavStep.Load(target);
    }

    public NavStep Forward()
    {
        if (_nativeIndex >= 0 && _nativeIndex < _native.Count - 1) return new NavStep.Native();
        if (_forward.Count == 0) return new NavStep.Nothing();
        var target = _forward[0];
        _forward.RemoveAt(0);
        // Everything the browser holds now sits behind the target.
        _back.AddRange(Middle.ToList());
        _native = []; _nativeIndex = -1;
        _pending = target;
        AwaitingLoad = true;
        return new NavStep.Load(target);
    }
}
