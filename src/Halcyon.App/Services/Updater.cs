using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Halcyon.Core;
using Velopack;
using Velopack.Exceptions;

namespace Halcyon.App.Services;

internal enum UpdateState
{
    /// <summary>From a zip or a developer build: there's no installer around it that could replace it.</summary>
    NotInstalled,
    Idle, Checking, Downloading, Ready, UpToDate, Failed,
}

/// <summary>
/// Updates an installed Halcyon from its GitHub releases (with Velopack). Looks about once a day and downloads in the
/// background; the update goes in when you choose "Restart to update", or else as you close Halcyon.
/// </summary>
internal sealed partial class Updater : ObservableObject
{
    public const string Repository = "https://github.com/abdoOmar01/Halcyon";
    /// <summary>For testing: a folder or address with packages, used instead of GitHub.</summary>
    private static readonly string? TestSource = Environment.GetEnvironmentVariable("HALCYON_UPDATE_SOURCE") is { Length: > 0 } s ? s : null;

    private readonly UpdateManager? _manager;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private VelopackAsset? _ready;
    private bool _windowsIsEnding;

    [ObservableProperty] public partial UpdateState State { get; private set; } = UpdateState.NotInstalled;
    /// <summary>The version being downloaded, or ready.</summary>
    [ObservableProperty] public partial string? Version { get; private set; }
    /// <summary>Download progress, 0 to 100.</summary>
    [ObservableProperty] public partial int Progress { get; private set; }
    [ObservableProperty] public partial string? Error { get; private set; }

    private static string LastCheckFile => Path.Combine(AppPaths.Root, "last-update-check");
    public DateTime? LastCheck => File.Exists(LastCheckFile) ? File.GetLastWriteTimeUtc(LastCheckFile) : null;

    public Updater()
    {
        var manager = TestSource is null ? new UpdateManager(new ReleaseSource(Repository)) : new UpdateManager(TestSource);
        if (!manager.IsInstalled || manager.IsPortable) return;
        _manager = manager;
        State = UpdateState.Idle;
        // Downloaded last time but not put in (Windows shut down, say).
        if (manager.UpdatePendingRestart is { } waiting) SetReady(waiting);
    }

    /// <summary>Starts the daily checks: the first half a minute from now, so it doesn't slow the start.</summary>
    public void Start()
    {
        if (_manager is null || (!AppPaths.IsDefaultRoot && TestSource is null)) return; // a separate test profile
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(1); // a failed check is tried again at the next one
            if (AppServices.Settings.Current.AutoUpdate && State is not UpdateState.Ready && UpdateSchedule.IsDue(LastCheck, DateTime.UtcNow))
                _ = CheckAsync();
        };
        _timer.Start();
    }

    /// <summary>Looks for a newer version and downloads it. Problems end up in <see cref="Error"/>, never in your way.</summary>
    public async Task CheckAsync()
    {
        if (_manager is null || State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Ready) return;
        State = UpdateState.Checking;
        Error = null;
        try
        {
            var update = await _manager.CheckForUpdatesAsync();
            await File.WriteAllTextAsync(LastCheckFile, "");
            if (update is null) { State = UpdateState.UpToDate; return; }

            Version = update.TargetFullRelease.Version.ToString();
            Progress = 0;
            State = UpdateState.Downloading;
            IProgress<int> progress = new Progress<int>(p => Progress = p); // back on this thread
            await _manager.DownloadUpdatesAsync(update, progress.Report); // checks what it downloaded
            SetReady(update.TargetFullRelease);
        }
        catch (Exception ex)
        {
            // Any problem here just means staying on this version, so nothing is left to end Halcyon.
            Version = null;
            Error = ex switch
            {
                HttpRequestException { StatusCode: { } code } => $"GitHub couldn't answer right now ({(int)code}). Try again later.",
                HttpRequestException or TaskCanceledException => "Couldn't reach GitHub. Is this PC online?",
                ChecksumFailedException => "The download was damaged, so it wasn't used.",
                AcquireLockFailedException => "Another update is already running.",
                _ => ex.Message,
            };
            State = UpdateState.Failed;
        }
    }

    private void SetReady(VelopackAsset asset)
    {
        _ready = asset;
        Version = asset.Version.ToString();
        State = UpdateState.Ready;
    }

    /// <summary>Windows is signing out or shutting down: no time to replace files safely. Next time, then.</summary>
    public void WindowsIsEnding() => _windowsIsEnding = true;

    /// <summary>
    /// Halcyon is closing: hands a downloaded update to the updater, which waits until Halcyon has gone. With automatic
    /// updates off, only "Restart to update" installs one.
    /// </summary>
    public void InstallOnExit(bool restart, params string[] restartArgs)
    {
        if (_manager is null || _ready is null || _windowsIsEnding) return;
        if (!restart && !AppServices.Settings.Current.AutoUpdate) return;
        try { _manager.WaitExitThenApplyUpdates(_ready, silent: true, restart, restartArgs); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
