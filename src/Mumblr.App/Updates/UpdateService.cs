using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;

namespace Mumblr.App.Updates;

/// <summary>
/// Checks the GitHub releases the portable package and the installer both come from. Updates are
/// never applied behind the user's back - the UI offers a button and restarts on demand.
/// </summary>
/// <summary>
/// The update check behind a seam, so the four outcomes can be tested. Claiming "latest build"
/// after a check that never happened is the failure this interface exists to keep covered.
/// </summary>
public interface IUpdateService
{
    string? AvailableVersion { get; }

    /// <summary>What was found is older than what is running: the way back from a pre-release.</summary>
    bool IsWayBack { get; }

    /// <summary>What is running is itself a pre-release. False when it is not an installed build.</summary>
    bool RunsPreRelease { get; }

    /// <param name="preReleases">
    /// True takes the newest release of either kind. False takes stable ones only, and on a pre-release
    /// also an older one, because that is what going back to stable means.
    /// </param>
    /// <param name="downloadProgress">
    /// Percent complete, raised from a worker thread while the package comes down. The check does
    /// the downloading too, so without this the caller cannot tell a long answer from a hung one.
    /// </param>
    Task<UpdateService.UpdateCheck> CheckAsync(
        bool preReleases, Action<int>? downloadProgress = null, CancellationToken cancellationToken = default);

    /// <summary>Another window of this installation is open. Installing would end it, with what is in it.</summary>
    bool OtherWindowsAreOpen { get; }

    /// <summary>False when there is nothing downloaded to apply, so the caller can say so.</summary>
    /// <param name="targetDirectory">The folder to come back to. Velopack would start in its own.</param>
    bool ApplyAndRestart(string targetDirectory);
}

public sealed class UpdateService : IUpdateService
{
    /// <summary>Where releases come from, and where "Project page" in the menu goes.</summary>
    public const string ProjectUrl = "https://github.com/0xMMA/mumblr";

    /// <summary>
    /// A private repository serves its releases only to an authenticated client. The token comes
    /// from the environment for the same reason the ElevenLabs key does: never from config, never
    /// from the repo. Unset is the normal case once the releases are public.
    /// </summary>
    public const string TokenVariable = "MUMBLR_GITHUB_TOKEN";

    /// <summary>The two channels release.yml packs for. A name that is not one of its is an empty feed.</summary>
    internal const string StableChannel = "win";
    internal const string PreReleaseChannel = "win-beta";

    private readonly Func<IUpdateSource> sourceFactory;
    private readonly IVelopackLocator? locator;
    private UpdateManager? manager;
    private UpdateInfo? pending;

    // prerelease: true is what lets the pre-releases be seen at all. The source filters with
    // `includePrereleases || !x.Prerelease`, so it means "stable and pre-release", not "pre-release
    // only". What keeps the two apart is the channel: a release that carries no
    // releases.<channel>.json is skipped, and stable releases carry no pre-release feed.
    //
    // GitHub is asked for the 10 most recent releases and no more. Pre-releases that pile up push
    // the newest stable one off that list, and a stable client then stops seeing updates - so
    // pre-release tags stay rare and throwaway ones get deleted.
    //
    // Built anew for every check, because it keeps the token it was built with: setting
    // MUMBLR_GITHUB_TOKEN would otherwise need a restart to take effect.
    public UpdateService(string repositoryUrl = ProjectUrl)
        : this(() => new GithubSource(repositoryUrl, AccessToken, prerelease: true), locator: null)
    {
    }

    internal UpdateService(Func<IUpdateSource> sourceFactory, IVelopackLocator? locator)
    {
        this.sourceFactory = sourceFactory;
        this.locator = locator;
    }

    /// <summary>
    /// Why a check produced no update. "Up to date" and "could not ask" look identical from the
    /// outside and must never be reported as the same thing - a private repository answers 404 to
    /// an unauthenticated client, and claiming "latest build" there is a lie, not an answer.
    /// </summary>
    public enum UpdateCheck
    {
        UpToDate,
        Available,
        NotInstalled,
        NoReleases,
        Failed,
    }

    /// <summary>Null until an update was found and downloaded.</summary>
    public string? AvailableVersion { get; private set; }

    public bool IsWayBack => pending is { IsDowngrade: true };

    public bool RunsPreRelease
    {
        get
        {
            try
            {
                return ManagerFor(StableChannel, allowOlder: false).CurrentVersion is { IsPrerelease: true };
            }
            catch (Exception)
            {
                // Not laid out by Velopack, so nothing it could update either.
                return false;
            }
        }
    }

    /// <summary>Looks for a newer release and downloads it, and says what actually happened.</summary>
    public async Task<UpdateCheck> CheckAsync(
        bool preReleases, Action<int>? downloadProgress = null, CancellationToken cancellationToken = default)
    {
        manager = null;
        pending = null;
        AvailableVersion = null;

        try
        {
            // The channel is baked into the package by vpk and by default a build only ever asks for
            // its own. Naming it is what makes the kind of release a setting instead of a matter of
            // which file was downloaded once.
            var allowOlder = !preReleases && RunsPreRelease;
            string[] channels = preReleases ? [PreReleaseChannel, StableChannel] : [StableChannel];

            ChannelAwareUpdateManager? from = null;
            UpdateInfo? newest = null;
            var any = false;

            foreach (var channel in channels)
            {
                var candidate = ManagerFor(channel, allowOlder);

                // A plain `dotnet run` or an unzipped build without the Velopack layout cannot update.
                if (!candidate.IsInstalled)
                    return UpdateCheck.NotInstalled;

                // Neither of these takes a token, and a stalled connection holds them for half an hour.
                var update = await candidate.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);

                if (update is null)
                {
                    // Null means "nothing newer" and "nothing at all" alike, and those must not sound
                    // the same: with no release to be found, every build would be the latest one.
                    any = any || await candidate.ChannelHasReleasesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (newest is null || update.TargetFullRelease.Version > newest.TargetFullRelease.Version)
                    (from, newest) = (candidate, update);
            }

            if (from is null || newest is null)
                return any ? UpdateCheck.UpToDate : UpdateCheck.NoReleases;

            await DownloadAsync(from, newest, downloadProgress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            manager = from;
            pending = newest;
            AvailableVersion = newest.TargetFullRelease.Version.ToString();
            return UpdateCheck.Available;
        }
        catch (Exception)
        {
            // Offline, rate limited, or a private repository answering 404 to an anonymous client.
            // Never block dictating over an update check - but never claim to be up to date either.
            return UpdateCheck.Failed;
        }
    }

    /// <summary>
    /// Only one process may download at a time, and every open window looks when one of them switches.
    /// Waiting for the other is not a failure: afterwards the package is there already.
    /// </summary>
    private static async Task DownloadAsync(
        UpdateManager from, UpdateInfo update, Action<int>? progress, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                await from.DownloadUpdatesAsync(update, progress, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (AcquireLockFailedException)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private ChannelAwareUpdateManager ManagerFor(string channel, bool allowOlder) => new(
        sourceFactory(),
        new UpdateOptions { ExplicitChannel = channel, AllowVersionDowngrade = allowOlder },
        locator);

    private static string? AccessToken
    {
        get
        {
            var token = Environment.GetEnvironmentVariable(TokenVariable);
            return string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        }
    }

    public bool OtherWindowsAreOpen
    {
        get
        {
            using var self = Process.GetCurrentProcess();
            var path = Environment.ProcessPath;
            var found = false;

            foreach (var process in Process.GetProcessesByName(self.ProcessName))
            {
                using (process)
                {
                    try
                    {
                        found |= process.Id != self.Id
                            && string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception)
                    {
                        // Gone in the meantime, or somebody else's.
                    }
                }
            }

            return found;
        }
    }

    /// <summary>
    /// Applies the downloaded update and restarts. Only call after the buffer was flushed. False
    /// when there is nothing to apply - a check that failed since dropped what there was, and
    /// returning quietly there is indistinguishable from a button that does nothing.
    /// </summary>
    public bool ApplyAndRestart(string targetDirectory)
    {
        if (manager is null || pending is null)
            return false;

        manager.ApplyUpdatesAndRestart(pending, [targetDirectory]);
        return true;
    }

    /// <summary>
    /// An UpdateManager that can also say whether its channel has any release at all.
    /// The source, the channel and the log are protected on the base class, which is the only
    /// reason this subclass exists - a Velopack that moves them breaks the build rather than
    /// quietly returning the wrong answer.
    /// </summary>
    private sealed class ChannelAwareUpdateManager(IUpdateSource source, UpdateOptions options, IVelopackLocator? locator)
        : UpdateManager(source, options, locator)
    {
        public async Task<bool> ChannelHasReleasesAsync()
        {
            var feed = await Source.GetReleaseFeed(Log, AppId, Channel).ConfigureAwait(false);
            return feed.Assets is { Length: > 0 };
        }
    }
}
