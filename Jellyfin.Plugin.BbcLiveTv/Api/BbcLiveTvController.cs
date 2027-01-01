using System;
using System.Linq;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using Jellyfin.Plugin.Shared.Streaming;
using Jellyfin.Plugin.Shared.Subtitles;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.LiveTv;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv.Api;

/// <summary>
/// The M3U playlist, XMLTV guide and stream playlists that Jellyfin's M3U tuner and XMLTV guide provider read.
/// Jellyfin fetches these itself without signing in, so they're protected by the plugin's own key instead.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("BbcLiveTv")]
public class BbcLiveTvController : ControllerBase
{
    private readonly BbcClient _bbc;
    private readonly GuideStore _guide;
    private readonly OpenStats _stats;
    private readonly StreamRemuxer _remuxer;
    private readonly FirstOpen _firstOpen;
    private readonly SubtitleStore _subtitles;
    private readonly DuplicateCheck _duplicates;
    private readonly ISessionManager _sessions;
    private readonly ILiveTvManager _liveTv;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<BbcLiveTvController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="BbcLiveTvController"/> class.
    /// </summary>
    /// <param name="bbc">The BBC client.</param>
    /// <param name="stats">The stream stats.</param>
    /// <param name="remuxer">The streaming engine.</param>
    /// <param name="firstOpen">Makes the first time a channel is opened faster.</param>
    /// <param name="subtitles">Which channels have subtitles.</param>
    /// <param name="duplicates">The duplicate check.</param>
    /// <param name="guide">The saved guide.</param>
    /// <param name="sessions">Instance of the <see cref="ISessionManager"/> interface.</param>
    /// <param name="liveTv">Instance of the <see cref="ILiveTvManager"/> interface.</param>
    /// <param name="lifetime">Instance of the <see cref="IHostApplicationLifetime"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{BbcLiveTvController}"/> interface.</param>
    public BbcLiveTvController(
        BbcClient bbc,
        OpenStats stats,
        StreamRemuxer remuxer,
        FirstOpen firstOpen,
        SubtitleStore subtitles,
        DuplicateCheck duplicates,
        GuideStore guide,
        ISessionManager sessions,
        ILiveTvManager liveTv,
        IHostApplicationLifetime lifetime,
        ILogger<BbcLiveTvController> logger)
    {
        _guide = guide;
        _duplicates = duplicates;
        _bbc = bbc;
        _stats = stats;
        _remuxer = remuxer;
        _sessions = sessions;
        _liveTv = liveTv;
        _lifetime = lifetime;
        _firstOpen = firstOpen;
        _subtitles = subtitles;
        _logger = logger;
    }

    /// <summary>
    /// Gets or sets how long a stream may run with no one watching its channel and nothing recording.
    /// </summary>
    internal static TimeSpan UnwatchedLimit { get; set; } = TimeSpan.FromMinutes(2);

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    private static bool IsKeyValid(PluginConfiguration config, string? key)
        => !string.IsNullOrEmpty(config.ApiKey)
            && key is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(config.ApiKey));

    /// <summary>
    /// Gets the M3U playlist of BBC channels.
    /// </summary>
    /// <param name="key">The plugin's key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The playlist.</returns>
    [HttpGet("playlist.m3u")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetPlaylist([FromQuery] string? key, CancellationToken cancellationToken)
    {
        var config = Config;
        if (!IsKeyValid(config, key))
        {
            return NotFound();
        }

        // Jellyfin reads the channel list when it refreshes, so the duplicate check runs now
        var skipped = await _duplicates.ForPlaylistAsync(config, cancellationToken).ConfigureAwait(false);
        var baseUrl = $"{Request.Scheme}://{Request.Host}{Request.PathBase}/BbcLiveTv";
        return Content(Feeds.BuildM3u(config, baseUrl, skipped), "audio/x-mpegurl", Encoding.UTF8);
    }

    /// <summary>
    /// Gets the XMLTV guide for the BBC channels, from the guide saved by the last channel refresh.
    /// </summary>
    /// <param name="key">The plugin's key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The guide.</returns>
    [HttpGet("guide.xml")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetGuide([FromQuery] string? key, CancellationToken cancellationToken)
    {
        var config = Config;
        if (!IsKeyValid(config, key))
        {
            return NotFound();
        }

        var xml = await Feeds.BuildXmlTvAsync(config, _guide, cancellationToken, _duplicates.Skipped(config)).ConfigureAwait(false);

        // Jellyfin reads the channel list just before the guide, so changes waiting for a refresh are in now
        if (config.PendingChannelChanges is { Length: > 0 } pending && Plugin.Instance is { } plugin)
        {
            config.PendingChannelChanges = [];
            plugin.SaveConfiguration();
            Activity.Add(ActivityKind.Refresh, $"Jellyfin picked up {pending.Length} channel list change{(pending.Length == 1 ? string.Empty : "s")}");
        }

        return Content(xml, MediaTypeNames.Application.Xml, Encoding.UTF8);
    }

    /// <summary>
    /// Gets a channel's stream at its old address, from before 1.18. It is repackaged like any other; only when Jellyfin's
    /// ffmpeg isn't found is it the BBC's own HLS playlist.
    /// </summary>
    /// <param name="channelId">The channel's id.</param>
    /// <param name="key">The plugin's key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The playlist.</returns>
    [HttpGet("stream/{channelId}.m3u8")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult> GetStream([FromRoute] string channelId, [FromQuery] string? key, CancellationToken cancellationToken)
    {
        var config = Config;
        var channel = BbcChannel.Find(channelId);
        if (!IsKeyValid(config, key) || channel is null)
        {
            return NotFound();
        }

        if (_remuxer.Available)
        {
            return await SendAsync(channel, config.MaxBitrate).ConfigureAwait(false);
        }

        try
        {
            var (playlist, fallbackUrl) = await _bbc.GetStreamPlaylistAsync(channel, config.MaxBitrate, cancellationToken).ConfigureAwait(false);
            if (_stats.Record(channel.Id, null))
            {
                _logger.LogInformation("BBC TV: opening {Channel}", channel.Name);
                Activity.Add(ActivityKind.Stream, playlist is null ? "Opened the stream (passed the BBC's playlist straight through)" : "Opened the stream", channel.Name);
            }

            if (playlist is null)
            {
                return Redirect(fallbackUrl);
            }

            Response.Headers.CacheControl = "no-cache";
            return Content(playlist, "application/vnd.apple.mpegurl", Encoding.UTF8);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "BBC TV: couldn't open {Channel}", channel.Name);
            _stats.Record(channel.Id, ex.Message);
            Activity.Add(ActivityKind.Error, "Couldn't open the stream: " + ex.Message, channel.Name);
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    /// <summary>
    /// Gets a channel as one continuous MPEG-TS stream, repackaged from the BBC's HLS by the streaming engine (see <see cref="StreamRemuxer"/>).
    /// </summary>
    /// <param name="channelId">The channel's id.</param>
    /// <param name="key">The plugin's key.</param>
    /// <returns>The stream.</returns>
    [HttpGet("live/{channelId}.ts")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetLiveStream([FromRoute] string channelId, [FromQuery] string? key)
    {
        var config = Config;
        var channel = BbcChannel.Find(channelId);
        if (!IsKeyValid(config, key) || channel is null)
        {
            return NotFound();
        }

        if (!_remuxer.Available)
        {
            _logger.LogWarning("BBC TV: Jellyfin's ffmpeg wasn't found, so {Channel} can't be repackaged", channel.Name);
            return Redirect($"{Request.PathBase}/BbcLiveTv/stream/{channel.Id}.m3u8?key={key}");
        }

        return await SendAsync(channel, config.MaxBitrate).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a channel until Jellyfin closes it, nobody uses it any more or Jellyfin stops. While it can't be played, the viewer gets a
    /// message: after a playback error Jellyfin's web player shows no picture on any channel until it is closed.
    /// </summary>
    private async Task<ActionResult> SendAsync(BbcChannel channel, int maxBitrate)
    {
        var aborted = HttpContext.RequestAborted;
        var address = $"{Request.Scheme}://{Request.Host}{Request.PathBase}{Request.Path}{Request.QueryString}";
        var opening = _firstOpen.Begin("/BbcLiveTv/playlist.m3u", [address], channel.Name);
        opening.Report = (message, name) => Activity.Add(ActivityKind.Stream, message, name);

        string? last = null;
        var failing = false;
        async Task<string> GetUrl(bool fresh, CancellationToken token)
        {
            try
            {
                last = await _bbc.GetStreamUrlAsync(channel, maxBitrate, fresh ? last : null, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                // It is tried again and again, but it is one failure.
                if (!failing)
                {
                    failing = true;
                    _stats.Record(channel.Id, ex.Message);
                }

                throw;
            }

            failing = false;
            opening.StatedRate = _bbc.StatedRate(channel);
            _stats.Record(channel.Id, null);
            return last;
        }

        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "video/mp2t";
        Response.Headers.CacheControl = "no-store";
        await Response.StartAsync(aborted).ConfigureAwait(false);

        // Jellyfin sometimes keeps a Live TV stream open after everyone has stopped watching it. And an open stream would hold
        // up Jellyfin's shutdown, as a live one never ends by itself.
        using var stream = CancellationTokenSource.CreateLinkedTokenSource(aborted, _lifetime.ApplicationStopping);
        using var running = ActiveStreams.Start(channel.Name, channel.Region, channel.Id, channel.Id);
        Shared.Cpu.CpuUse.Opened(channel.Id, address);
        var guard = StopWhenUnwatchedAsync(channel, stream, running);
        try
        {
            await _remuxer.CopyToAsync(
                GetUrl,
                Response.Body,
                channel.Name,
                stream.Token,
                running,
                () => _subtitles.Saw(channel.Id, SubtitleTrack.Ttml, "DASH", DateTime.UtcNow),
                opening,
                () => ChannelLogoFiles.Card(channel),
                follower: _bbc.FollowCaptions(channel)).ConfigureAwait(false);
        }
        finally
        {
            await stream.CancelAsync().ConfigureAwait(false);
            await guard.ConfigureAwait(false);
        }

        return new EmptyResult();
    }

    private async Task StopWhenUnwatchedAsync(BbcChannel channel, CancellationTokenSource stream, ActiveStream running)
    {
        var unwatchedSince = DateTime.UtcNow;
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stream.Token).ConfigureAwait(false);
                if (await InUseAsync(channel, stream.Token).ConfigureAwait(false))
                {
                    unwatchedSince = DateTime.UtcNow;
                    running.IdleSince = null;
                    continue;
                }

                running.IdleSince ??= unwatchedSince;
                if (DateTime.UtcNow - unwatchedSince >= UnwatchedLimit)
                {
                    _logger.LogInformation("BBC TV: no one is watching {Channel} and nothing is recording it; stopping it", channel.Name);
                    Activity.Add(ActivityKind.Stream, "Nobody is watching or recording; stopping", channel.Name);
                    await stream.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The stream has ended
        }
    }

    private async Task<bool> InUseAsync(BbcChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            // By name, as Jellyfin lists it. A name that isn't one of ours (renamed in Jellyfin, say) might be this one: keep it then.
            static string Listed(string? name) => string.Join(' ', (name ?? string.Empty).Replace(',', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var known = BbcChannel.All.Select(c => Listed(c.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool MayBeOurs(string name) => string.Equals(name, Listed(channel.Name), StringComparison.OrdinalIgnoreCase) || !known.Contains(name);
            if (_sessions.Sessions.Any(s => s.NowPlayingItem?.Type == BaseItemKind.TvChannel && MayBeOurs(Listed(s.NowPlayingItem.Name))))
            {
                return true;
            }

            var timers = await _liveTv.GetTimers(new TimerQuery(), cancellationToken).ConfigureAwait(false);
            return timers.Items.Any(t => t.Status == RecordingStatus.InProgress && MayBeOurs(Listed(t.ChannelName)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "BBC TV: couldn't check whether {Channel} is in use", channel.Name);
            return true;
        }
    }
}
