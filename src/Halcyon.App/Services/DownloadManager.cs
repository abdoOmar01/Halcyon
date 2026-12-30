using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Web.WebView2.Core;
using Halcyon.Core;

namespace Halcyon.App.Services;

internal sealed partial class DownloadItem : ObservableObject
{
    private CoreWebView2DownloadOperation? _op;

    public long Id { get; init; }
    public string Url { get; init; } = "";
    [ObservableProperty] public partial string FilePath { get; set; } = "";
    [ObservableProperty] public partial long Received { get; set; }
    [ObservableProperty] public partial long Total { get; set; }
    [ObservableProperty] public partial string State { get; set; } = "InProgress";
    [ObservableProperty] public partial bool IsPaused { get; set; }

    /// <summary>The page view it came from, which has to stay until it's done (<see cref="DownloadManager.HasActive"/>).</summary>
    internal CoreWebView2? From { get; init; }

    public string FileName => Path.GetFileName(FilePath);
    /// <summary>What the pause button does now, for screen readers.</summary>
    public string PauseLabel => (IsPaused ? "Resume " : "Pause ") + FileName;
    public bool IsActive => State == "InProgress";
    public bool IsDone => State == "Completed";
    public double Percent => Total > 0 ? 100.0 * Received / Total : 0;
    public bool IsIndeterminate => IsActive && Total <= 0;

    public string Status => State switch
    {
        "InProgress" when IsPaused => $"Paused — {Size(Received)}{(Total > 0 ? " of " + Size(Total) : "")}",
        "InProgress" => (Total > 0 ? $"{Size(Received)} of {Size(Total)}" : Size(Received)) + SpeedText,
        "Completed" => Size(Total > 0 ? Total : Received),
        "Interrupted" => "Failed",
        "Cancelled" => "Cancelled",
        _ => File.Exists(FilePath) ? "Done" : "Removed",
    };

    private readonly DownloadSpeed _speed = new();

    /// <summary>" · 850 KB/s · 5 s left" while it's downloading and the speed is known; empty otherwise.</summary>
    private string SpeedText
    {
        get
        {
            if (IsPaused || _speed.BytesPerSecond <= 0) return "";
            var left = DownloadSpeed.TimeLeft(Received, Total, _speed.BytesPerSecond);
            return " · " + DownloadSpeed.Format(_speed.BytesPerSecond) + (left.Length > 0 ? " · " + left : "");
        }
    }

    /// <summary>Called about once a second while it's downloading (DownloadManager's timer).</summary>
    internal void SampleSpeed(DateTime now)
    {
        _speed.Sample(Received, now);
        Refresh();
    }

    partial void OnReceivedChanged(long value) => Refresh();
    partial void OnTotalChanged(long value) => Refresh();
    partial void OnIsPausedChanged(bool value) { Refresh(); OnPropertyChanged(nameof(PauseLabel)); }
    partial void OnFilePathChanged(string value) { OnPropertyChanged(nameof(FileName)); OnPropertyChanged(nameof(PauseLabel)); }
    partial void OnStateChanged(string value) { Refresh(); OnPropertyChanged(nameof(IsActive)); OnPropertyChanged(nameof(IsDone)); }

    private void Refresh()
    {
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsIndeterminate));
    }

    internal void Attach(CoreWebView2DownloadOperation op) => _op = op;

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0.#} MB",
        _ => $"{bytes / 1073741824.0:0.##} GB",
    };

    [RelayCommand]
    private void Open()
    {
        if (!File.Exists(FilePath)) return;
        // Ask before anything that runs code, whatever SmartScreen said about it.
        // Windows also marks the file as downloaded, and Defender scans it.
        if (DownloadSafety.IsRunnable(FilePath))
        {
            var from = Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : "a website";
            var app = System.Windows.Application.Current;
            var owner = app.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive) ?? app.MainWindow;
            var r = Controls.AeroDialog.Show(owner, new()
            {
                Heading = $"Open {FileName}?", Icon = "IconShield", OkText = "Open", CancelText = "Don't open", SafeDefault = true,
                Message = $"This file can run programs and change your PC. It came from {from}.\nOnly open it if you trust where it came from.",
            });
            if (!r.Ok) return;
        }
        Process.Start(new ProcessStartInfo(FilePath) { UseShellExecute = true });
    }

    [RelayCommand]
    private void ShowInFolder()
    {
        if (File.Exists(FilePath)) Process.Start("explorer.exe", $"/select,\"{FilePath}\"");
        else if (Directory.Exists(Path.GetDirectoryName(FilePath))) Process.Start("explorer.exe", $"\"{Path.GetDirectoryName(FilePath)}\"");
    }

    [RelayCommand]
    private void Cancel() => _op?.Cancel();

    [RelayCommand]
    private void PauseResume()
    {
        if (_op is null) return;
        if (IsPaused) { if (_op.CanResume) { _op.Resume(); IsPaused = false; } }
        else { _op.Pause(); IsPaused = true; }
    }
}

/// <summary>Replaces Edge's download bubble with our own list, persisted to SQLite.</summary>
internal sealed class DownloadManager
{
    private readonly HalcyonDatabase _db;
    private readonly SettingsStore _settings;

    public ObservableCollection<DownloadItem> Items { get; } = [];
    /// <summary>Private-window downloads: listed while private windows are open, never written to the database.</summary>
    private readonly HashSet<DownloadItem> _private = [];
    private long _nextPrivateId = -1;

    /// <summary>Measures the speed of running downloads once a second; runs only while there are any.</summary>
    private readonly System.Windows.Threading.DispatcherTimer _speedTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public DownloadManager(HalcyonDatabase db, SettingsStore settings)
    {
        _db = db;
        _settings = settings;
        _speedTimer.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            var active = Items.Where(i => i.IsActive).ToList();
            foreach (var item in active) item.SampleSpeed(now);
            if (active.Count == 0) _speedTimer.Stop();
        };
        foreach (var r in db.Downloads.All(50))
        {
            // Anything "in progress" from a previous run was interrupted.
            var state = r.State == "InProgress" ? "Interrupted" : r.State;
            Items.Add(new DownloadItem { Id = r.Id, Url = r.Url, FilePath = r.Path, Total = r.TotalBytes, Received = r.TotalBytes, State = state });
        }
    }

    /// <summary>Takes over a tab's downloads. <paramref name="started"/> tells the tab's window, which opens its flyout.</summary>
    public void Attach(CoreWebView2 core, bool isPrivate, Action<DownloadItem> started) =>
        core.DownloadStarting += (_, e) => OnDownloadStarting(core, e, isPrivate, started);

    /// <summary>
    /// Is something still downloading from this view? If it's taken down, the engine finishes the download but no longer says
    /// how it's going, and it can't be stopped any more. So a closed tab's view is kept, out of sight, until then.
    /// </summary>
    public bool HasActive(CoreWebView2 core) => Items.Any(i => i.IsActive && i.From == core);
    /// <summary>A download finished, failed or was cancelled.</summary>
    public event Action? Ended;
    /// <summary>The same, saying which (not when the engine stopped, and all of them with it).</summary>
    public event Action<DownloadItem>? Finished;

    /// <summary>The last private window closed: drop its downloads from the list (the files stay on disk).</summary>
    public void ForgetPrivate()
    {
        foreach (var item in _private.Where(i => !i.IsActive).ToList()) { Items.Remove(item); _private.Remove(item); }
    }

    private void OnDownloadStarting(CoreWebView2 core, CoreWebView2DownloadStartingEventArgs e, bool isPrivate, Action<DownloadItem> started)
    {
        // Halcyon's own download list replaces Edge's bubble. Except, with SmartScreen off, for programs: the engine
        // then holds them until you press "Keep", which only its own bubble offers.
        e.Handled = _settings.Current.SmartScreen || !DownloadSafety.IsRunnable(e.ResultFilePath);
        var op = e.DownloadOperation;

        var folder = _settings.Current.DownloadDirectory;
        Directory.CreateDirectory(folder);
        var suggested = Path.GetFileName(e.ResultFilePath);
        if (string.IsNullOrWhiteSpace(suggested)) suggested = "download";
        e.ResultFilePath = UniquePath(Path.Combine(folder, suggested));

        var total = (long)(op.TotalBytesToReceive ?? 0);
        var id = isPrivate ? _nextPrivateId-- : _db.Downloads.Add(op.Uri, e.ResultFilePath, total);
        var item = new DownloadItem { Id = id, Url = op.Uri, FilePath = e.ResultFilePath, Total = total, From = core };
        if (isPrivate) _private.Add(item);
        item.Attach(op);
        Items.Insert(0, item);

        op.BytesReceivedChanged += (_, _) =>
        {
            item.Received = op.BytesReceived;
            if (op.TotalBytesToReceive is { } t) item.Total = (long)t;
        };
        op.StateChanged += (_, _) =>
        {
            item.State = op.State switch
            {
                CoreWebView2DownloadState.Completed => "Completed",
                CoreWebView2DownloadState.Interrupted =>
                    op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? "Cancelled" : "Interrupted",
                _ => "InProgress",
            };
            if (op.State == CoreWebView2DownloadState.Completed)
            {
                item.Total = op.BytesReceived;
                SoundFx.Play(Sound.Chime);
            }
            item.FilePath = op.ResultFilePath;
            if (item.State != "InProgress" && !isPrivate) _db.Downloads.Update(item.Id, item.State, item.Total);
            if (item.IsActive) return;
            Ended?.Invoke();
            Finished?.Invoke(item);
        };
        item.SampleSpeed(DateTime.UtcNow); // the starting point
        _speedTimer.Start();
        started(item);
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    /// <summary>The web engine stopped, and running downloads with it.</summary>
    public void EngineExited()
    {
        foreach (var item in Items.Where(i => i.IsActive).ToList())
        {
            item.State = "Interrupted";
            if (!_private.Contains(item)) _db.Downloads.Update(item.Id, item.State, item.Total);
        }
        Ended?.Invoke();
    }

    public void ClearFinished()
    {
        _db.Downloads.ClearFinished();
        foreach (var item in Items.Where(i => !i.IsActive).ToList()) Items.Remove(item);
    }

    /// <summary>Clear-on-exit: the whole list goes (the files stay on disk). Private-window downloads were never saved.</summary>
    public void ForgetAll()
    {
        _db.Downloads.Clear();
        foreach (var item in Items.Where(i => !_private.Contains(i)).ToList()) Items.Remove(item);
    }

    public int ActiveCount => Items.Count(i => i.IsActive);
}
