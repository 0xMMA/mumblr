using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Mumblr.App.Updates;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace Mumblr.App.Tests;

/// <summary>
/// Against the real Velopack with a made-up feed: which release it offers across two channels is its
/// decision, and a fake would only repeat what this repo believes about it.
/// </summary>
public sealed class UpdateServiceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"mumblr-updates-{Guid.NewGuid():N}");
    private readonly FeedSource feed = new();

    public UpdateServiceTests() => Directory.CreateDirectory(root);

    public void Dispose() => TestDirectories.Delete(root);

    private UpdateService Running(string version) =>
        new(() => feed, new TestVelopackLocator("mumblr", version, root));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    // On stable releases: never a pre-release, never an older one.
    [InlineData("0.3.2", false, "0.3.2", "0.4.0-beta.1", null)]
    [InlineData("0.3.1", false, "0.3.2", "0.4.0-beta.1", "0.3.2")]
    [InlineData("0.4.1", false, "0.4.0", "0.4.0-beta.1", null)]
    // With pre-releases: whatever is newest, so the stable release that ends a round of betas as well.
    [InlineData("0.3.2", true, "0.3.2", "0.4.0-beta.1", "0.4.0-beta.1")]
    [InlineData("0.4.0-beta.1", true, "0.3.2", "0.4.0-beta.2", "0.4.0-beta.2")]
    [InlineData("0.4.0-beta.2", true, "0.4.0", "0.4.0-beta.2", "0.4.0")]
    [InlineData("0.4.0-beta.2", true, "0.3.2", "0.4.0-beta.2", null)]
    [InlineData("0.4.0", true, "0.4.0", "0.4.0-beta.2", null)]
    // From a pre-release to stable: an update once there is one, and the way back until then.
    [InlineData("0.4.0-beta.2", false, "0.4.0", "0.4.0-beta.2", "0.4.0")]
    public async Task Offers_the_newest_release_of_the_kind_that_was_asked_for(
        string running, bool preReleases, string stable, string preRelease, string? offered)
    {
        feed.Publish(UpdateService.StableChannel, stable);
        feed.Publish(UpdateService.PreReleaseChannel, preRelease);
        var service = Running(running);

        var outcome = await service.CheckAsync(preReleases, cancellationToken: Token);

        outcome.ShouldBe(offered is null ? UpdateService.UpdateCheck.UpToDate : UpdateService.UpdateCheck.Available);
        service.AvailableVersion.ShouldBe(offered);
        service.IsWayBack.ShouldBeFalse();
    }

    [Fact]
    public async Task Stable_on_a_pre_release_is_the_way_back()
    {
        feed.Publish(UpdateService.StableChannel, "0.3.1");
        feed.Publish(UpdateService.StableChannel, "0.3.2");
        feed.Publish(UpdateService.PreReleaseChannel, "0.4.0-beta.2");
        var service = Running("0.4.0-beta.1");

        (await service.CheckAsync(preReleases: true, cancellationToken: Token)).ShouldBe(UpdateService.UpdateCheck.Available);
        service.AvailableVersion.ShouldBe("0.4.0-beta.2");

        (await service.CheckAsync(preReleases: false, cancellationToken: Token)).ShouldBe(UpdateService.UpdateCheck.Available);
        service.AvailableVersion.ShouldBe("0.3.2");
        service.IsWayBack.ShouldBeTrue();

        // The one that was turned down is not left lying where something could still install it.
        Directory.GetFiles(root, "*.nupkg").Select(Path.GetFileName).ShouldBe(["mumblr-0.3.2-full.nupkg"]);
    }

    [Fact]
    public async Task Nothing_published_is_not_up_to_date()
    {
        var service = Running("0.3.2");

        (await service.CheckAsync(preReleases: true, cancellationToken: Token)).ShouldBe(UpdateService.UpdateCheck.NoReleases);

        // One of the two is enough to know.
        feed.Publish(UpdateService.StableChannel, "0.3.2");
        (await service.CheckAsync(preReleases: true, cancellationToken: Token)).ShouldBe(UpdateService.UpdateCheck.UpToDate);
    }

    [Fact]
    public async Task A_check_that_fails_takes_what_was_found_with_it()
    {
        feed.Publish(UpdateService.StableChannel, "0.3.2");
        var service = Running("0.3.1");
        await service.CheckAsync(preReleases: false, cancellationToken: Token);

        feed.Offline = true;

        (await service.CheckAsync(preReleases: false, cancellationToken: Token)).ShouldBe(UpdateService.UpdateCheck.Failed);
        service.AvailableVersion.ShouldBeNull();
        service.ApplyAndRestart(root).ShouldBeFalse();
    }

    [Fact]
    public async Task Another_window_that_is_downloading_is_waited_for()
    {
        feed.Publish(UpdateService.StableChannel, "0.3.2");
        var service = Running("0.3.1");

        // What Velopack throws while another process holds its lock. The lock itself belongs to the
        // process, so this one cannot stand in its own way, and the exception has no public constructor.
        feed.DownloadFailures.Enqueue(
            (Exception)RuntimeHelpers.GetUninitializedObject(typeof(AcquireLockFailedException)));

        (await service.CheckAsync(preReleases: false, cancellationToken: Token)).ShouldBe(UpdateService.UpdateCheck.Available);
        service.AvailableVersion.ShouldBe("0.3.2");
    }

    [Fact]
    public async Task A_feed_that_does_not_answer_can_be_given_up()
    {
        feed.Stalled = new TaskCompletionSource();
        using var cancellation = new CancellationTokenSource();
        var checking = Running("0.3.1").CheckAsync(preReleases: false, cancellationToken: cancellation.Token);

        cancellation.Cancel();

        (await checking.WaitAsync(TimeSpan.FromSeconds(5), Token)).ShouldBe(UpdateService.UpdateCheck.Failed);
    }

    [Theory]
    [InlineData("0.4.0-beta.1", true)]
    [InlineData("0.4.0", false)]
    public void Knows_whether_a_pre_release_is_running(string version, bool expected) =>
        Running(version).RunsPreRelease.ShouldBe(expected);

    [Fact]
    public void A_build_that_was_not_installed_runs_no_pre_release() =>
        new UpdateService(() => feed, locator: null).RunsPreRelease.ShouldBeFalse();

    private sealed class FeedSource : IUpdateSource
    {
        private readonly Dictionary<string, List<VelopackAsset>> channels = [];

        public bool Offline { get; set; }
        public TaskCompletionSource? Stalled { get; set; }
        public Queue<Exception> DownloadFailures { get; } = [];

        public void Publish(string channel, string version)
        {
            var content = Content(version);
            if (!channels.TryGetValue(channel, out var assets))
                channels[channel] = assets = [];

            assets.Add(new VelopackAsset
            {
                PackageId = "mumblr",
                Version = SemanticVersion.Parse(version),
                Type = VelopackAssetType.Full,
                FileName = $"mumblr-{version}-full.nupkg",
                SHA1 = Convert.ToHexString(SHA1.HashData(content)),
                SHA256 = Convert.ToHexString(SHA256.HashData(content)),
                Size = content.Length,
            });
        }

        private static byte[] Content(string version) => System.Text.Encoding.UTF8.GetBytes($"package {version}");

        public async Task<VelopackAssetFeed> GetReleaseFeed(
            IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
        {
            if (Offline)
                throw new HttpRequestException("offline");

            if (Stalled is not null)
                await Stalled.Task;

            return new VelopackAssetFeed { Assets = [.. channels.GetValueOrDefault(channel, [])] };
        }

        public Task DownloadReleaseEntry(
            IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default)
        {
            if (DownloadFailures.TryDequeue(out var failure))
                throw failure;

            File.WriteAllBytes(localFile, Content(releaseEntry.Version.ToString()));
            return Task.CompletedTask;
        }
    }
}
