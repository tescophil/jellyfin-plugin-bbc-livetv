using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using Jellyfin.Plugin.BbcLiveTv.Status;
using Jellyfin.Plugin.Shared.LiveTvDedupe;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// The duplicate check shared with the Pluto TV and Plex TV plugins (shared/common/ChannelDedupe.cs). By default BBC is the
/// highest priority, so the BBC plugin normally leaves nothing out, but it publishes which of its channels work so the
/// lower-priority plugins can leave their copies out. It only leaves a channel out itself when a higher-priority tuner
/// (one named above BBC in the priority list, or a tuner the list doesn't name) has a working copy.
/// </summary>
public sealed class DuplicateCheck : IDisposable
{
    /// <summary>
    /// This plugin's name in the duplicate-check priority list.
    /// </summary>
    public const string DedupeName = "BBC";

    /// <summary>
    /// How long Jellyfin's request for the channel list waits for a check before it gets the last result.
    /// </summary>
    private static readonly TimeSpan _playlistWait = TimeSpan.FromSeconds(20);

    private readonly ChannelDedupe _dedupe;
    private readonly BbcClient _bbc;
    private readonly OpenStats _stats;
    private readonly GuideStore _guide;
    private readonly ILogger<DuplicateCheck> _logger;
    private readonly ConcurrentDictionary<string, (bool Ok, DateTime At)> _offered = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private Task? _current;
    private HashSet<string>? _sent;

    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicateCheck"/> class.
    /// </summary>
    /// <param name="bbc">The BBC client.</param>
    /// <param name="stats">The stream stats.</param>
    /// <param name="guide">The saved guide, to compare schedules.</param>
    /// <param name="configurationManager">Instance of the <see cref="IConfigurationManager"/> interface.</param>
    /// <param name="paths">Instance of the <see cref="IApplicationPaths"/> interface.</param>
    /// <param name="services">The service provider, to find Jellyfin's tuners.</param>
    /// <param name="httpFactory">Instance of the <see cref="IHttpClientFactory"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{DuplicateCheck}"/> interface.</param>
    public DuplicateCheck(
        BbcClient bbc,
        OpenStats stats,
        GuideStore guide,
        IConfigurationManager configurationManager,
        IApplicationPaths paths,
        IServiceProvider services,
        IHttpClientFactory httpFactory,
        ILogger<DuplicateCheck> logger)
    {
        _bbc = bbc;
        _stats = stats;
        _guide = guide;
        _logger = logger;
        _dedupe = new ChannelDedupe(DedupeName, configurationManager, paths, services, httpFactory, logger);
        _stats.Changed += OnStatsChanged;
    }

    /// <summary>
    /// Gets the result of the last check, or <c>null</c> before the first one.
    /// </summary>
    public DuplicateResult? Last { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a check is running.
    /// </summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _current is { IsCompleted: false };
            }
        }
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <summary>
    /// Takes the duplicate-check settings from the plugin's configuration.
    /// </summary>
    /// <param name="config">The plugin's configuration.</param>
    /// <returns>The settings.</returns>
    public static DedupeSettings SettingsOf(PluginConfiguration config) => new()
    {
        Enabled = config.DuplicateCheck,
        Priority = config.DuplicatePriority,
        RequireWorkingCopy = config.DuplicateRequireWorking,
        LooseMatching = string.Equals(config.DuplicateMatching, "Loose", StringComparison.OrdinalIgnoreCase),
        CompareSchedules = config.DuplicateCompareSchedules,
        AlwaysKeep = config.DuplicateAlwaysKeep,
        AlwaysSkip = config.DuplicateAlwaysSkip,
    };

    /// <summary>
    /// Gets the ids of the channels left out at the last check (none when the check is off).
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <returns>The channel ids.</returns>
    public IReadOnlySet<string> Skipped(PluginConfiguration config)
        => config.DuplicateCheck && Last is { } last
            ? last.Skipped.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Runs a check for Jellyfin's channel list request, waiting a little for it, and remembers what Jellyfin was sent.
    /// When the check takes longer it carries on in the background and the last result is used now.
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The ids of the channels to leave out.</returns>
    public async Task<IReadOnlySet<string>> ForPlaylistAsync(PluginConfiguration config, CancellationToken cancellationToken)
    {
        // Reading the other M3U tuners' channels can make Jellyfin fetch this plugin's playlist again; that nested
        // request must not start (or wait for) another check.
        if (!IsRunning)
        {
            var task = Start();
            try
            {
                await task.WaitAsync(_playlistWait, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Activity.Add(ActivityKind.Info, "The duplicate check is taking a while, so Jellyfin got the channel list from the last check");
            }
        }

        var skipped = Skipped(config);
        lock (_lock)
        {
            _sent = skipped.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        return skipped;
    }

    /// <summary>
    /// Starts a check in the background, unless one is running.
    /// </summary>
    /// <returns>The running check.</returns>
    public Task Start()
    {
        lock (_lock)
        {
            if (_current is { IsCompleted: false })
            {
                return _current;
            }

            _current = Task.Run(RunAsync);
            return _current;
        }
    }

    /// <summary>
    /// Publishes which channels work for the other plugins' duplicate checks.
    /// </summary>
    public void Publish()
    {
        var config = Config;
        var channels = Channels(config);
        ChannelDedupe.Mark(channels, config.DuplicateCheck && Last is { } last ? last.Skipped : []);
        _dedupe.Publish(channels, string.IsNullOrEmpty(config.TunerHostId) ? null : config.TunerHostId, SettingsOf(config));
    }

    /// <summary>
    /// Tells the other plugins about changed settings, so they needn't wait for this plugin's next check.
    /// </summary>
    public void PublishSettings() => _dedupe.PublishSettings(SettingsOf(Config));

    /// <inheritdoc />
    public void Dispose()
    {
        _stats.Changed -= OnStatsChanged;
    }

    private void OnStatsChanged(object? sender, EventArgs e) => Publish();

    private async Task RunAsync()
    {
        try
        {
            var config = Config;
            await CheckOfferedAsync(config).ConfigureAwait(false);
            var settings = SettingsOf(config);
            if (!settings.Enabled)
            {
                Last = new DuplicateResult(DateTime.UtcNow, [], [], [], []);
                Publish();
                return;
            }

            var mine = Channels(config).Where(c => c.Published).ToList();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var tunerId = string.IsNullOrEmpty(config.TunerHostId) ? null : config.TunerHostId;
            var result = await _dedupe.FindSkipsAsync(mine, settings, tunerId, (c, ct) => ScheduleAsync(c, config, ct), cts.Token).ConfigureAwait(false);
            var before = Last?.Skipped.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Last = new DuplicateResult(DateTime.UtcNow, result.Skipped, result.Kept, result.Sources, result.Notes);
            Publish();

            var now = result.Skipped.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (before is null || !before.SetEquals(now))
            {
                Activity.Add(
                    ActivityKind.Refresh,
                    string.Create(CultureInfo.InvariantCulture, $"Duplicate check: {result.Skipped.Count} channel{(result.Skipped.Count == 1 ? string.Empty : "s")} left out")
                        + (result.Sources.Count == 0 ? "; no other tuners in Live TV" : "; other sources: " + string.Join("; ", result.Sources)));
                foreach (var skip in result.Skipped)
                {
                    Activity.Add(ActivityKind.Info, "Left out as a duplicate of " + skip.Reason, skip.Name);
                }
            }

            NoteIfJellyfinIsBehind(now);
        }
        catch (Exception ex)
        {
            // Keep the last result rather than suddenly adding every duplicate back
            _logger.LogWarning(ex, "BBC TV: the duplicate check failed");
            Activity.Add(ActivityKind.Warning, "The duplicate check failed, so the last result stands: " + ex.Message);
        }
    }

    /// <summary>
    /// Gets a channel's programmes from the saved guide, for the duplicate check to compare with another tuner's.
    /// </summary>
    private async Task<IReadOnlyList<DedupeProgramme>> ScheduleAsync(DedupeChannel channel, PluginConfiguration config, CancellationToken cancellationToken)
    {
        var ours = BbcChannel.All.Where(c => c.Id == channel.Key).ToList();
        var guide = await _guide.ForGuideAsync(ours, config, cancellationToken).ConfigureAwait(false);
        return guide.SelectMany(g => g.Programmes).Select(p => new DedupeProgramme
        {
            Start = p.Start.ToUniversalTime(),
            Stop = p.End.ToUniversalTime(),
            Title = p.Title,
            SubTitle = p.Subtitle,
        }).ToList();
    }

    /// <summary>
    /// When the check's result differs from the channel list Jellyfin last got, notes it as a pending change, so it
    /// waits for Refresh Channels like every other change.
    /// </summary>
    private void NoteIfJellyfinIsBehind(HashSet<string> now)
    {
        HashSet<string>? sent;
        lock (_lock)
        {
            sent = _sent;
        }

        if (sent is null || sent.SetEquals(now) || Plugin.Instance is not { } plugin)
        {
            return;
        }

        var change = string.Create(CultureInfo.InvariantCulture, $"Duplicate check: {now.Count} channel{(now.Count == 1 ? string.Empty : "s")} to leave out (was {sent.Count})");
        var config = plugin.Configuration;
        var pending = (config.PendingChannelChanges ?? []).Where(p => !p.StartsWith("Duplicate check:", StringComparison.Ordinal)).ToList();
        pending.Add(change);
        config.PendingChannelChanges = [.. pending];
        plugin.SaveConfiguration();
    }

    /// <summary>
    /// Asks the BBC's media selector for a stream for each channel turned on that hasn't streamed since the last check,
    /// so the other plugins know whether it works without having to open it (it only answers in the UK).
    /// </summary>
    private async Task CheckOfferedAsync(PluginConfiguration config)
    {
        var stats = _stats.Snapshot();
        var due = Feeds.EnabledChannels(config)
            .Where(c => LastKnown(c.Id, stats) is not { } known || DateTime.UtcNow - known.At > TimeSpan.FromHours(6))
            .ToList();
        using var limiter = new SemaphoreSlim(4);
        await Task.WhenAll(due.Select(async channel =>
        {
            await limiter.WaitAsync().ConfigureAwait(false);
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await _bbc.GetStreamUrlAsync(channel, config.MaxBitrate, null, cts.Token).ConfigureAwait(false);
                _offered[channel.Id] = (true, DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "BBC TV: no stream offered for {Channel}", channel.Name);
                _offered[channel.Id] = (false, DateTime.UtcNow);
            }
            finally
            {
                limiter.Release();
            }
        })).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a channel works, from whichever happened last: a stream opened, a stream that failed, or a check.
    /// </summary>
    private (bool Ok, DateTime At)? LastKnown(string channelId, IReadOnlyDictionary<string, ChannelStats> stats)
    {
        (bool Ok, DateTime At)? known = _offered.TryGetValue(channelId, out var offered) ? offered : null;
        if (stats.TryGetValue(channelId, out var s))
        {
            if (s.Opens > 0 && (known is null || s.LastOpened > known.Value.At))
            {
                known = (true, s.LastOpened);
            }

            if (s.LastErrorAt is { } errorAt && (known is null || errorAt >= known.Value.At))
            {
                known = (false, errorAt);
            }
        }

        return known;
    }

    private List<DedupeChannel> Channels(PluginConfiguration config)
    {
        var stats = _stats.Snapshot();
        var enabled = Feeds.EnabledChannels(config).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return BbcChannel.All.Select(c => new DedupeChannel
        {
            Key = c.Id,
            Name = c.Name,
            GuideIds = [c.Id, c.Vpid, c.IblId],
            Working = LastKnown(c.Id, stats)?.Ok,
            Published = enabled.Contains(c.Id),
        }).ToList();
    }
}
