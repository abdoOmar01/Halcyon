using System.Net.Http;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace Halcyon.App.Services;

/// <summary>
/// Where updates come from: Halcyon's GitHub releases. GitHub's list of releases answers only 60 questions an hour for
/// everyone behind the same internet address. When it refuses, the latest release's own files say what's new: those have no
/// such limit. They only list the small update from the version just before, and nothing says which one that was. On any other
/// version it would leave a mix of old and new files, so this way always takes the whole package.
/// </summary>
internal sealed class ReleaseSource(string repository, IUpdateSource list) : IUpdateSource
{
    public ReleaseSource(string repository) : this(repository, new GithubSource(repository, null, false)) { }

    /// <summary>The last answer came from the release's files, so that's where its packages are fetched too.</summary>
    private bool _direct;

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId, VelopackAsset? latestLocalRelease)
    {
        _direct = false;
        try { return await list.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease); }
        catch (HttpRequestException ex) when (ex.StatusCode is not null) // it answered, but with no
        {
            _direct = true;
            var feed = await new SimpleWebSource($"{repository}/releases/latest/download").GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease);
            return new VelopackAssetFeed { Assets = [.. feed.Assets.Where(a => a.Type == VelopackAssetType.Full)] };
        }
    }

    public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default) =>
        !_direct
            ? list.DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken)
            // By version, not "latest": a newer one may have come out since.
            : new SimpleWebSource($"{repository}/releases/download/v{releaseEntry.Version}").DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken);
}
