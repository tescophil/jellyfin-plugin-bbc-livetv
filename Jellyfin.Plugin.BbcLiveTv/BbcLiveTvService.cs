using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv;

/// <summary>
/// A Live TV service that offers the BBC's live channels and their iPlayer schedules.
/// </summary>
public class BbcLiveTvService : ILiveTvService
{
    private readonly BbcClient _bbc;
    private readonly ILogger<BbcLiveTvService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="BbcLiveTvService"/> class.
    /// </summary>
    /// <param name="bbc">The BBC client.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{BbcLiveTvService}"/> interface.</param>
    public BbcLiveTvService(BbcClient bbc, ILogger<BbcLiveTvService> logger)
    {
        _bbc = bbc;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "BBC iPlayer";

    /// <inheritdoc />
    public string HomePageUrl => "https://www.bbc.co.uk/iplayer/guide";

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <inheritdoc />
    public Task<IEnumerable<ChannelInfo>> GetChannelsAsync(CancellationToken cancellationToken)
    {
        var config = Config;
        var channels = BbcChannel.All
            .Where(channel => IsEnabled(channel, config))
            .Select(channel => new ChannelInfo
            {
                Id = channel.Id,
                Name = channel.Name,
                Number = channel.Number,
                CallSign = channel.Name,
                ChannelType = ChannelType.TV,
                ChannelGroup = "BBC",
                IsHD = channel.Vpid.EndsWith("_hd", StringComparison.Ordinal),
                Tags = channel.IsKids ? ["Kids"] : [],
                ImageUrl = channel.LogoUrl,
                HasImage = channel.LogoUrl is not null,
            })
            .ToList();
        return Task.FromResult<IEnumerable<ChannelInfo>>(channels);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<ProgramInfo>> GetProgramsAsync(string channelId, DateTime startDateUtc, DateTime endDateUtc, CancellationToken cancellationToken)
    {
        var channel = BbcChannel.Find(channelId);
        if (channel is null)
        {
            return [];
        }

        var config = Config;
        var withImages = config.EnableProgrammeImages;
        if (config.GuideHours > 0)
        {
            var limit = DateTime.UtcNow.AddHours(config.GuideHours);
            if (endDateUtc > limit)
            {
                endDateUtc = limit;
            }
        }

        var programmes = await _bbc.GetScheduleAsync(channel, startDateUtc, endDateUtc, cancellationToken).ConfigureAwait(false);
        return programmes.Select(programme => ToProgramInfo(channel, programme, withImages)).ToList();
    }

    /// <inheritdoc />
    public Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
    {
        var channel = GetChannel(channelId);

        // The actual URL is looked up when the stream is opened (RequiresOpening), so this needs no request to the BBC
        return Task.FromResult<List<MediaSourceInfo>>([CreateMediaSource(channel, $"https://open.live.bbc.co.uk/{channel.Vpid}.m3u8")]);
    }

    /// <inheritdoc />
    public async Task<MediaSourceInfo> GetChannelStream(string channelId, string streamId, CancellationToken cancellationToken)
    {
        var channel = GetChannel(channelId);
        var url = await _bbc.GetPlaybackUrlAsync(channel, Config.MaxBitrate, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("BBC Live TV: opening {Channel} from {Url}", channel.Name, url);
        return CreateMediaSource(channel, url);
    }

    /// <inheritdoc />
    public Task CloseLiveStream(string id, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ResetTuner(string id, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<IEnumerable<TimerInfo>> GetTimersAsync(CancellationToken cancellationToken)
        => Task.FromResult<IEnumerable<TimerInfo>>([]);

    /// <inheritdoc />
    public Task<IEnumerable<SeriesTimerInfo>> GetSeriesTimersAsync(CancellationToken cancellationToken)
        => Task.FromResult<IEnumerable<SeriesTimerInfo>>([]);

    /// <inheritdoc />
    public Task<SeriesTimerInfo> GetNewTimerDefaultsAsync(CancellationToken cancellationToken, ProgramInfo? program = null)
    {
        var defaults = new SeriesTimerInfo
        {
            PostPaddingSeconds = 0,
            PrePaddingSeconds = 0,
            RecordAnyChannel = false,
            RecordAnyTime = false,
            RecordNewOnly = false,
        };

        if (program is not null)
        {
            defaults.ChannelId = program.ChannelId;
            defaults.ProgramId = program.Id;
            defaults.Name = program.Name;
            defaults.StartDate = program.StartDate;
            defaults.EndDate = program.EndDate;
        }

        return Task.FromResult(defaults);
    }

    /// <inheritdoc />
    public Task CreateTimerAsync(TimerInfo info, CancellationToken cancellationToken) => throw RecordingNotSupported();

    /// <inheritdoc />
    public Task CreateSeriesTimerAsync(SeriesTimerInfo info, CancellationToken cancellationToken) => throw RecordingNotSupported();

    /// <inheritdoc />
    public Task UpdateTimerAsync(TimerInfo updatedTimer, CancellationToken cancellationToken) => throw RecordingNotSupported();

    /// <inheritdoc />
    public Task UpdateSeriesTimerAsync(SeriesTimerInfo info, CancellationToken cancellationToken) => throw RecordingNotSupported();

    /// <inheritdoc />
    public Task CancelTimerAsync(string timerId, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task CancelSeriesTimerAsync(string timerId, CancellationToken cancellationToken) => Task.CompletedTask;

    private static bool IsEnabled(BbcChannel channel, PluginConfiguration config)
        => (!channel.IsRegional || config.IncludeRegionalChannels)
            && !config.DisabledChannels.Contains(channel.Id, StringComparer.OrdinalIgnoreCase);

    private static BbcChannel GetChannel(string channelId)
        => BbcChannel.Find(channelId) ?? throw new ArgumentException($"Unknown BBC channel {channelId}", nameof(channelId));

    private static NotSupportedException RecordingNotSupported()
        => new("Recording isn't supported for BBC iPlayer channels. Most BBC programmes are on iPlayer after they air.");

    private static ProgramInfo ToProgramInfo(BbcChannel channel, BbcProgramme programme, bool withImages)
    {
        var category = programme.Category ?? string.Empty;
        var info = new ProgramInfo
        {
            Id = $"{channel.Id}_{programme.Id}",
            ChannelId = channel.Id,
            Name = programme.Title,
            EpisodeTitle = programme.Subtitle,
            Overview = programme.Description,
            ShortOverview = programme.ShortDescription,
            StartDate = programme.Start,
            EndDate = programme.End,
            IsRepeat = programme.IsRepeat,
            IsLive = programme.IsLive,
            IsSeries = !string.IsNullOrEmpty(programme.Subtitle),
            SeriesId = programme.SeriesId,
            ShowId = programme.SeriesId,
            IsNews = channel.IsNews || category.Contains("News", StringComparison.OrdinalIgnoreCase),
            IsKids = channel.IsKids || category.Contains("Children", StringComparison.OrdinalIgnoreCase),
            IsSports = category.Contains("Sport", StringComparison.OrdinalIgnoreCase),
            IsMovie = category.Contains("Film", StringComparison.OrdinalIgnoreCase),
            Etag = Hash(string.Join('|', programme.Title, programme.Subtitle, programme.Description, programme.Start.Ticks, programme.End.Ticks, programme.ImageUrl)),
        };

        if (!string.IsNullOrEmpty(programme.Category))
        {
            info.Genres.Add(programme.Category);
        }

        if (withImages && programme.ImageUrl is not null)
        {
            info.ImageUrl = programme.ImageUrl;
            info.HasImage = true;
        }

        return info;
    }

    private static MediaSourceInfo CreateMediaSource(BbcChannel channel, string url)
    {
        var source = new MediaSourceInfo
        {
            Id = Hash(channel.Id),
            Name = channel.Name,
            Path = url,
            Protocol = MediaProtocol.Http,
            Container = "hls",
            MediaStreams =
            [
                new MediaStream { Type = MediaStreamType.Video, Index = -1, IsInterlaced = true },
                new MediaStream { Type = MediaStreamType.Audio, Index = -1 },
            ],
            RequiresOpening = true,
            RequiresClosing = true,
            IsInfiniteStream = true,
            IsRemote = true,

            // Clients can't play the BBC's playlists directly (and may not be in the UK), so Jellyfin remuxes them
            SupportsDirectPlay = false,
            SupportsDirectStream = true,
            SupportsTranscoding = true,
            RequiredHttpHeaders = new Dictionary<string, string> { ["User-Agent"] = BbcClient.UserAgent },
        };
        source.InferTotalBitrate();
        return source;
    }

    private static string Hash(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)), 0, 16).ToLowerInvariant();
}
