using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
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

namespace Jellyfin.Plugin.BbcLiveTv.Api;

/// <summary>
/// What's being watched and recorded on the BBC channels, for the plugin's status page. Admins only.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("BbcLiveTv/Status")]
public class StatusController : ControllerBase
{
    private readonly ISessionManager _sessionManager;
    private readonly ILibraryManager _libraryManager;
    private readonly ILiveTvManager _liveTvManager;
    private readonly StreamStats _stats;
    private readonly IConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="StatusController"/> class.
    /// </summary>
    /// <param name="sessionManager">Instance of the <see cref="ISessionManager"/> interface.</param>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="liveTvManager">Instance of the <see cref="ILiveTvManager"/> interface.</param>
    /// <param name="stats">The stream stats.</param>
    /// <param name="configurationManager">Instance of the <see cref="IConfigurationManager"/> interface.</param>
    public StatusController(ISessionManager sessionManager, ILibraryManager libraryManager, ILiveTvManager liveTvManager, StreamStats stats, IConfigurationManager configurationManager)
    {
        _configurationManager = configurationManager;
        _sessionManager = sessionManager;
        _libraryManager = libraryManager;
        _liveTvManager = liveTvManager;
        _stats = stats;
    }

    /// <summary>
    /// Gets what's being watched, recorded and scheduled on the BBC channels.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The status.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<StatusDto>> GetStatus(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var config = Plugin.Instance?.Configuration;
        var enabled = config is null ? BbcChannel.All.ToList() : Feeds.EnabledChannels(config).ToList();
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

        var watching = new List<WatchingDto>();
        foreach (var session in _sessionManager.Sessions)
        {
            var item = session.NowPlayingItem;
            if (item is null || item.Type != BaseItemKind.TvChannel)
            {
                continue;
            }

            var channel = Lookup(item.Id);
            if (channel is null)
            {
                continue;
            }

            watching.Add(new WatchingDto
            {
                ChannelId = channel.Id,
                ChannelName = channel.Name,
                ItemId = item.Id,
                Programme = CurrentProgramme(item.Id, now),
                UserName = session.UserName ?? string.Empty,
                DeviceName = session.DeviceName ?? string.Empty,
                Client = session.Client ?? string.Empty,
                RemoteEndPoint = session.RemoteEndPoint ?? string.Empty,
                IsPaused = session.PlayState?.IsPaused ?? false,
                PlayMethod = session.PlayState?.PlayMethod?.ToString() ?? string.Empty,
                Transcoding = session.TranscodingInfo is { } t
                    ? $"{t.VideoCodec ?? "?"}/{t.AudioCodec ?? "?"}{(t.Bitrate is { } b ? $" @ {b / 1000000.0:0.#} Mbps" : string.Empty)}"
                    : null,
            });
        }

        var timers = await _liveTvManager.GetTimers(new TimerQuery(), cancellationToken).ConfigureAwait(false);
        var recordings = new List<RecordingDto>();
        foreach (var timer in timers.Items)
        {
            var channel = FromExternal(timer.ExternalChannelId) ?? (timer.ChannelId == Guid.Empty ? null : Lookup(timer.ChannelId));
            if (channel is null || timer.Status is RecordingStatus.Completed or RecordingStatus.Cancelled or RecordingStatus.Error)
            {
                continue;
            }

            recordings.Add(new RecordingDto
            {
                TimerId = timer.Id,
                ChannelId = channel.Id,
                ChannelName = channel.Name,
                Name = timer.Name,
                EpisodeTitle = timer.ProgramInfo?.EpisodeTitle,
                Start = timer.StartDate,
                End = timer.EndDate,
                IsRecording = timer.Status == RecordingStatus.InProgress,
                IsSeries = !string.IsNullOrEmpty(timer.SeriesTimerId),
            });
        }

        var seriesTimers = await _liveTvManager.GetSeriesTimers(new SeriesTimerQuery(), cancellationToken).ConfigureAwait(false);
        var series = seriesTimers.Items
            .Select(t => (Timer: t, Channel: FromExternal(t.ExternalChannelId) ?? (t.ChannelId == Guid.Empty ? null : Lookup(t.ChannelId))))
            .Where(t => t.Channel is not null || t.Timer.RecordAnyChannel)
            .Select(t => new SeriesDto
            {
                Name = t.Timer.Name,
                ChannelName = t.Timer.RecordAnyChannel ? "Any channel" : t.Channel!.Name,
                NewOnly = t.Timer.RecordNewOnly,
            })
            .ToList();

        var stats = _stats.Snapshot();
        var channels = enabled.Select(channel =>
        {
            stats.TryGetValue(channel.Id, out var s);
            return new ChannelDto
            {
                Id = channel.Id,
                Name = channel.Name,
                Number = channel.Number,
                LogoUrl = channel.LogoUrl,
                Viewers = watching.Count(w => w.ChannelId == channel.Id),
                IsRecording = recordings.Any(r => r.ChannelId == channel.Id && r.IsRecording),
                LastOpened = s?.LastOpened,
                Opens = s?.Opens ?? 0,
                Failures = s?.Failures ?? 0,
                LastError = s?.LastError,
                LastErrorAt = s?.LastErrorAt,
            };
        }).ToList();

        return new StatusDto
        {
            ServerTime = now,
            Channels = channels,
            Watching = watching,
            Recordings = recordings.Where(r => r.IsRecording).OrderBy(r => r.End).ToList(),
            Scheduled = recordings.Where(r => !r.IsRecording).OrderBy(r => r.Start).Take(20).ToList(),
            SeriesRecordings = series,
        };
    }

    /// <summary>
    /// Works out the ids Jellyfin's M3U tuner gives the BBC channels: "m3u_", then the MD5 of the tuner's URL,
    /// then the MD5 of the channel's stream URL.
    /// </summary>
    private Dictionary<string, BbcChannel> TunerChannelIds(Configuration.PluginConfiguration? config)
    {
        var ids = new Dictionary<string, BbcChannel>(StringComparer.OrdinalIgnoreCase);
        if (config is null)
        {
            return ids;
        }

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
                var streamUrl = $"{streamBase}/stream/{channel.Id}.m3u8?key={config.ApiKey}";
                ids[prefix + streamUrl.GetMD5().ToString("N", CultureInfo.InvariantCulture)] = channel;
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
