using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Status;
using Jellyfin.Plugin.Shared.Cpu;
using Jellyfin.Plugin.Shared.Subtitles;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.LiveTv;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv.Api;

/// <summary>
/// The data behind the plugin's status page: what's streaming, who's watching, what's recording and scheduled, the
/// channels and the activity log. Admins only.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("BbcLiveTv/Status")]
public class StatusController : ControllerBase
{
    private readonly ISessionManager _sessionManager;
    private readonly ILibraryManager _libraryManager;
    private readonly ILiveTvManager _liveTvManager;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly OpenStats _stats;
    private readonly IConfigurationManager _configurationManager;
    private readonly LiveTvRegistration _registration;
    private readonly DuplicateCheck _duplicates;
    private readonly GuideStore _guideStore;
    private readonly SubtitleStore _subtitles;
    private readonly ILogger<StatusController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="StatusController"/> class.
    /// </summary>
    /// <param name="sessionManager">Instance of the <see cref="ISessionManager"/> interface.</param>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="liveTvManager">Instance of the <see cref="ILiveTvManager"/> interface.</param>
    /// <param name="mediaSourceManager">Instance of the <see cref="IMediaSourceManager"/> interface.</param>
    /// <param name="stats">The stream stats.</param>
    /// <param name="configurationManager">Instance of the <see cref="IConfigurationManager"/> interface.</param>
    /// <param name="registration">The tuner and guide registration.</param>
    /// <param name="duplicates">The duplicate check.</param>
    /// <param name="guideStore">The saved guide.</param>
    /// <param name="subtitles">Which channels have subtitles.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{StatusController}"/> interface.</param>
    public StatusController(
        ISessionManager sessionManager,
        ILibraryManager libraryManager,
        ILiveTvManager liveTvManager,
        IMediaSourceManager mediaSourceManager,
        OpenStats stats,
        IConfigurationManager configurationManager,
        LiveTvRegistration registration,
        DuplicateCheck duplicates,
        GuideStore guideStore,
        SubtitleStore subtitles,
        ILogger<StatusController> logger)
    {
        _guideStore = guideStore;
        _subtitles = subtitles;
        _duplicates = duplicates;
        _configurationManager = configurationManager;
        _sessionManager = sessionManager;
        _libraryManager = libraryManager;
        _liveTvManager = liveTvManager;
        _mediaSourceManager = mediaSourceManager;
        _stats = stats;
        _registration = registration;
        _logger = logger;
    }

    /// <summary>
    /// Gets what's streaming, watched, recorded and scheduled on the BBC channels, and the channels themselves.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The status.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult> GetStatus(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var config = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        var enabled = Feeds.EnabledChannels(config).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var channelItems = new Dictionary<Guid, BbcChannel>();
        var externalIds = TunerChannelIds(config);

        BbcChannel? FromExternal(string? externalId)
            => externalId is not null && externalIds.TryGetValue(externalId, out var c) ? c : BbcChannel.FromExternalId(externalId);

        BbcChannel? Lookup(Guid itemId)
        {
            if (channelItems.TryGetValue(itemId, out var known))
            {
                return known;
            }

            var channel = _libraryManager.GetItemById(itemId) is LiveTvChannel item ? FromExternal(item.ExternalId) : null;
            if (channel is not null)
            {
                channelItems[itemId] = channel;
            }

            return channel;
        }

        // Who's watching which channel
        var viewers = new List<(BbcChannel Channel, Guid ItemId, object Viewer)>();
        foreach (var session in _sessionManager.Sessions)
        {
            var item = session.NowPlayingItem;
            if (item is null || item.Type != BaseItemKind.TvChannel || Lookup(item.Id) is not { } channel)
            {
                continue;
            }

            var t = session.TranscodingInfo;
            viewers.Add((channel, item.Id, new
            {
                User = session.UserName ?? "Someone",
                Device = session.DeviceName,
                session.Client,
                Address = session.RemoteEndPoint,
                Method = session.PlayState?.PlayMethod?.ToString(),
                Paused = session.PlayState?.IsPaused ?? false,
                t?.VideoCodec,
                t?.AudioCodec,
                VideoDirect = t?.IsVideoDirect,
                AudioDirect = t?.IsAudioDirect,
                t?.Bitrate,
                t?.Height,
                HwAccel = t?.HardwareAccelerationType?.ToString(),
            }));
        }

        // Recordings in progress and coming up
        var recording = new List<(BbcChannel Channel, string Title, DateTime Ends)>();
        List<object>? upcoming = [];
        var timersKnown = true;
        try
        {
            var timers = await _liveTvManager.GetTimers(new TimerQuery(), cancellationToken).ConfigureAwait(false);
            foreach (var timer in timers.Items.OrderBy(t => t.StartDate))
            {
                var channel = FromExternal(timer.ExternalChannelId) ?? (timer.ChannelId == Guid.Empty ? null : Lookup(timer.ChannelId));
                if (channel is null || timer.Status is RecordingStatus.Completed or RecordingStatus.Cancelled or RecordingStatus.Error || timer.EndDate <= now)
                {
                    continue;
                }

                if (timer.Status == RecordingStatus.InProgress)
                {
                    recording.Add((channel, timer.Name, timer.EndDate));
                }
                else
                {
                    upcoming.Add(new
                    {
                        Title = timer.Name,
                        Episode = timer.ProgramInfo?.EpisodeTitle,
                        Channel = channel.Name,
                        ChannelId = channel.Id,
                        Start = timer.StartDate,
                        End = timer.EndDate,
                        Series = !string.IsNullOrEmpty(timer.SeriesTimerId),
                    });
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "BBC TV: couldn't read the Live TV recordings");
            timersKnown = false;
            upcoming = null;
        }

        // A channel is streaming if someone's watching it, it's recording, or an ffmpeg is still reading it
        var reading = CpuUse.Read();
        var running = ActiveStreams.List().GroupBy(s => s.ChannelId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var feed = reading.Ready && reading.Machine is null
            ? null
            : running.ToDictionary(r => r.Key, r => r.Value.Sum(s => reading.Of(s.FfmpegPid()) ?? 0), StringComparer.OrdinalIgnoreCase);
        var playback = CpuUse.Playback(reading, _mediaSourceManager);
        var stats = _stats.Snapshot();
        var streaming = BbcChannel.All
            .Where(c => viewers.Any(v => v.Channel == c) || recording.Any(r => r.Channel == c) || running.ContainsKey(c.Id))
            .Select(c =>
            {
                stats.TryGetValue(c.Id, out var s);
                var active = running.GetValueOrDefault(c.Id);
                DateTime? started = active is not null ? active[0].Started : s is { Opens: > 0 } && s.LastOpened <= now ? s.LastOpened : null;
                var itemId = viewers.FirstOrDefault(v => v.Channel == c).ItemId;
                var picture = active?[^1].Picture;
                return new
                {
                    c.Id,
                    c.Name,
                    Logo = c.LogoUrl,
                    c.Region,
                    Source = picture?.Label,
                    SourceDetail = picture?.Detail,
                    Programme = itemId == Guid.Empty ? null : CurrentProgramme(itemId, now),
                    Started = started,
                    Seconds = started is null ? (long?)null : (long)(now - started.Value).TotalSeconds,
                    Cpu = feed is null ? (double?)null : feed.GetValueOrDefault(c.Id) + playback.GetValueOrDefault(c.Id),
                    FeedCpu = feed?.GetValueOrDefault(c.Id),
                    PlaybackCpu = playback.GetValueOrDefault(c.Id),
                    Viewers = viewers.Where(v => v.Channel == c).Select(v => v.Viewer).ToList(),
                    Recording = recording.Where(r => r.Channel == c).Select(r => new { r.Title, Ends = r.Ends }).ToList(),
                };
            })
            .OrderByDescending(s => s.Seconds ?? 0)
            .ToList();

        var lastGuide = _guideStore.Last;
        var subtitles = _subtitles.All();
        var numbers = Feeds.ChannelNumbers(config);
        var schemeNumbers = Feeds.SchemeNumbers(config);
        var customNumbers = Feeds.NumberOverrides(config);
        var duplicates = config.DuplicateCheck ? _duplicates.Last : null;
        var channels = BbcChannel.All
            .Select(c =>
            {
                stats.TryGetValue(c.Id, out var s);
                var isEnabled = enabled.Contains(c.Id);
                var failing = s?.LastErrorAt is { } errorAt && (s.Opens == 0 || errorAt >= s.LastOpened);
                var noGuide = isEnabled && lastGuide is not null && lastGuide.EmptyChannels.Contains(c.Id, StringComparer.OrdinalIgnoreCase);
                var duplicate = isEnabled ? duplicates?.Skipped.FirstOrDefault(d => string.Equals(d.Key, c.Id, StringComparison.OrdinalIgnoreCase)) : null;
                var state = !isEnabled ? "off" : duplicate is not null ? "duplicate" : failing ? "failing" : s is { Opens: > 0 } ? "working" : "untested";
                return new
                {
                    c.Id,
                    c.Name,
                    Number = numbers.TryGetValue(c.Id, out var number) ? number : null,
                    SchemeNumber = schemeNumbers.TryGetValue(c.Id, out var schemeNumber) ? schemeNumber : null,
                    CustomNumber = customNumbers.TryGetValue(c.Id, out var customNumber) ? customNumber : null,
                    Logo = c.LogoUrl,
                    c.Region,
                    c.Group,
                    c.IsRegional,
                    Enabled = isEnabled,
                    State = state,
                    Subtitles = subtitles.TryGetValue(c.Id, out var tracks) ? tracks.Select(t => new { t.Format, t.Language, t.Source, t.Seen }) : null,
                    Error = duplicate is not null ? "Left out as a duplicate of " + duplicate.Reason : failing ? s!.LastError : noGuide ? "No programmes in the last guide" : null,
                    ErrorAt = failing ? s!.LastErrorAt : noGuide ? lastGuide!.Finished : (DateTime?)null,
                    Count = s?.Opens ?? 0,
                    Last = s is { Opens: > 0 } ? s.LastOpened : (DateTime?)null,
                    Failures = s?.Failures ?? 0,
                };
            })
            .ToList();

        var (refreshing, progress, byPlugin, stage) = _registration.GuideRefreshState();
        var streamsCpu = feed?.Values.Sum() + playback.Values.Sum();
        return Ok(new
        {
            ServerTime = now,
            InLiveTv = _registration.IsRegistered(),
            Streams = streaming,
            StreamsCpu = streamsCpu,
            CpuReady = reading.Ready,
            MachineCpu = reading.Machine,
            Cores = Environment.ProcessorCount,
            Watching = viewers.Count,
            RecordingCount = timersKnown ? recording.Count : (int?)null,
            Upcoming = upcoming,
            Channels = channels,
            Guide = lastGuide,
            GuideHours = config.GuideHours,
            ShowChannelNumbers = config.ShowChannelNumbers,
            PendingChanges = config.PendingChannelChanges ?? [],
            Duplicates = new
            {
                Enabled = config.DuplicateCheck,
                Running = _duplicates.IsRunning,
                Last = _duplicates.Last,
                DefaultPriority = Shared.LiveTvDedupe.DedupeSettings.DefaultPriority,
            },
            GuideRefreshing = refreshing,
            GuideProgress = progress,
            GuideStage = stage,
            GuideRefreshByPlugin = byPlugin,
            Version = Plugin.Instance?.Version.ToString(),
        });
    }

    /// <summary>
    /// Gets the plugin's activity log.
    /// </summary>
    /// <param name="after">The last entry already seen, or 0 for all of them.</param>
    /// <returns>The entries, oldest first.</returns>
    [HttpGet("Activity")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult GetActivity([FromQuery] long after = 0)
        => Ok(Activity.Since(after).Select(e => new { e.Id, e.Time, Kind = e.Kind.ToString(), e.Channel, e.Message }));

    /// <summary>
    /// Empties the activity log.
    /// </summary>
    /// <returns>That it worked.</returns>
    [HttpPost("Activity/Clear")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult ClearActivity()
    {
        Activity.Clear();
        return Ok(new { Cleared = true });
    }

    /// <summary>
    /// Fetches and saves the guide from the BBC again, then runs Jellyfin's Refresh Guide task.
    /// </summary>
    /// <returns>Whether it started.</returns>
    [HttpPost("RefreshGuide")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult RefreshGuide()
    {
        var started = _registration.RefreshGuideNow();
        return Ok(new { Started = started, Message = started ? "Refresh Channels started." : "Jellyfin is already refreshing its channels and guide." });
    }

    /// <summary>
    /// Turns channels on or off.
    /// </summary>
    /// <param name="request">The channels and whether they should be on.</param>
    /// <returns>How many channels changed.</returns>
    [HttpPost("Channels")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult SetChannels([FromBody] ChannelSelection request)
    {
        var plugin = Plugin.Instance;
        if (plugin is null || request.Ids.Count == 0)
        {
            return BadRequest();
        }

        var config = plugin.Configuration;
        var disabled = config.DisabledChannels.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (var channel in request.Ids.Select(BbcChannel.Find).OfType<BbcChannel>())
        {
            if (request.Enabled ? disabled.Remove(channel.Id) : disabled.Add(channel.Id))
            {
                names.Add(channel.Name);
            }
        }

        if (names.Count > 0)
        {
            config.DisabledChannels = [.. disabled.Order(StringComparer.OrdinalIgnoreCase)];
            var change = (request.Enabled ? "Turned on " : "Turned off ") + string.Join(", ", names);
            Activity.Add(ActivityKind.Info, change + "; waiting for Refresh Channels");
            AddPendingChange(plugin, change);
        }

        return Ok(new { Changed = names.Count });
    }

    /// <summary>
    /// Sets a channel's number by hand, or puts it back to the numbering scheme's.
    /// </summary>
    /// <param name="request">The channel and its number, or an empty number to use the scheme's.</param>
    /// <returns>The channel's number now.</returns>
    [HttpPost("ChannelNumber")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult SetChannelNumber([FromBody] ChannelNumberRequest request)
    {
        var plugin = Plugin.Instance;
        var channel = BbcChannel.Find(request.Id);
        var number = request.Number?.Trim();
        if (plugin is null || channel is null || (!string.IsNullOrEmpty(number) && !Feeds.IsValidNumber(number)))
        {
            return BadRequest(new { Message = "Channel numbers are a whole number, optionally with a sub-number, such as 101 or 101.1." });
        }

        var config = plugin.Configuration;
        var overrides = Feeds.NumberOverrides(config).Where(o => !string.Equals(o.Key, channel.Id, StringComparison.OrdinalIgnoreCase))
            .Select(o => $"{o.Key}={o.Value}").ToList();
        if (!string.IsNullOrEmpty(number))
        {
            overrides.Add($"{channel.Id}={number}");
        }

        config.ChannelNumberOverrides = [.. overrides.Order(StringComparer.OrdinalIgnoreCase)];
        var change = string.IsNullOrEmpty(number) ? $"{channel.Name}: number set back to the numbering scheme's" : $"{channel.Name}: number set to {number}";
        Activity.Add(ActivityKind.Info, change + "; waiting for Refresh Channels");
        AddPendingChange(plugin, change);
        return Ok(new { Number = Feeds.ChannelNumbers(config).TryGetValue(channel.Id, out var now) ? now : null });
    }

    /// <summary>
    /// Runs the duplicate check now. What it finds reaches Jellyfin at the next Refresh Channels.
    /// </summary>
    /// <returns>Accepted.</returns>
    [HttpPost("Duplicates/Check")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public ActionResult CheckDuplicates()
    {
        _ = _duplicates.Start();
        return Accepted();
    }

    /// <summary>
    /// Saves a channel list change without telling Jellyfin, so it waits for the next guide refresh, and notes it
    /// for the Channels tab. Saving this way doesn't raise the configuration-changed event that refreshes the guide.
    /// </summary>
    private static void AddPendingChange(Plugin plugin, string change)
    {
        var config = plugin.Configuration;
        config.PendingChannelChanges = [.. config.PendingChannelChanges ?? [], change];
        plugin.SaveConfiguration();
    }

    /// <summary>
    /// Works out the ids Jellyfin's M3U tuner gives the BBC channels: "m3u_", then the MD5 of the tuner's URL,
    /// then the MD5 of the channel's stream URL.
    /// </summary>
    private Dictionary<string, BbcChannel> TunerChannelIds(Configuration.PluginConfiguration config)
    {
        var ids = new Dictionary<string, BbcChannel>(StringComparer.OrdinalIgnoreCase);
        var tuners = _configurationManager.GetConfiguration<LiveTvOptions>("livetv").TunerHosts;
        foreach (var tuner in tuners.Where(t => string.Equals(t.Id, config.TunerHostId, StringComparison.OrdinalIgnoreCase) || (t.Url ?? string.Empty).Contains("/BbcLiveTv/", StringComparison.OrdinalIgnoreCase)))
        {
            var end = tuner.Url.IndexOf("/playlist.m3u", StringComparison.OrdinalIgnoreCase);
            if (end < 0)
            {
                continue;
            }

            var prefix = "m3u_" + tuner.Url.GetMD5().ToString("N", CultureInfo.InvariantCulture);
            var streamBase = tuner.Url[..end];
            foreach (var channel in BbcChannel.All)
            {
                // Jellyfin may still have a channel by its old .m3u8 address until its next guide refresh
                foreach (var streamUrl in new[] { $"{streamBase}/stream/{channel.Id}.m3u8?key={config.ApiKey}", Feeds.StreamUrl(streamBase, channel.Id, config.ApiKey) })
                {
                    ids[prefix + streamUrl.GetMD5().ToString("N", CultureInfo.InvariantCulture)] = channel;
                }
            }
        }

        return ids;
    }

    private string? CurrentProgramme(Guid channelItemId, DateTime now)
    {
        var programmes = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.LiveTvProgram],
            ChannelIds = [channelItemId],
            MaxStartDate = now,
            MinEndDate = now,
            Limit = 1,
        });
        if (programmes.Count == 0)
        {
            return null;
        }

        var programme = programmes[0];
        return programme is LiveTvProgram { EpisodeTitle: { Length: > 0 } episode } ? $"{programme.Name}: {episode}" : programme.Name;
    }
}
