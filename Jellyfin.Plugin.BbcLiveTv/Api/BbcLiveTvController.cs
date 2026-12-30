using System;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using Jellyfin.Plugin.BbcLiveTv.Status;
using Jellyfin.Plugin.Shared.Streaming;
using Jellyfin.Plugin.Shared.Subtitles;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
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
    private readonly StreamStats _stats;
    private readonly StreamRepackager _repackager;
    private readonly FirstOpen _firstOpen;
    private readonly SubtitleStore _subtitles;
    private readonly DuplicateCheck _duplicates;
    private readonly ILogger<BbcLiveTvController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="BbcLiveTvController"/> class.
    /// </summary>
    /// <param name="bbc">The BBC client.</param>
    /// <param name="stats">The stream stats.</param>
    /// <param name="repackager">The stream repackager.</param>
    /// <param name="firstOpen">Makes the first time a channel is opened faster.</param>
    /// <param name="subtitles">Which channels have subtitles.</param>
    /// <param name="duplicates">The duplicate check.</param>
    /// <param name="guide">The saved guide.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{BbcLiveTvController}"/> interface.</param>
    public BbcLiveTvController(BbcClient bbc, StreamStats stats, StreamRepackager repackager, FirstOpen firstOpen, SubtitleStore subtitles, DuplicateCheck duplicates, GuideStore guide, ILogger<BbcLiveTvController> logger)
    {
        _guide = guide;
        _duplicates = duplicates;
        _bbc = bbc;
        _stats = stats;
        _repackager = repackager;
        _firstOpen = firstOpen;
        _subtitles = subtitles;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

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

        if (_repackager.Available)
        {
            return await RepackageAsync(channel, config.MaxBitrate, cancellationToken).ConfigureAwait(false);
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
    /// Gets a channel as one continuous MPEG-TS stream, repackaged from the BBC's HLS by Jellyfin's ffmpeg.
    /// </summary>
    /// <param name="channelId">The channel's id.</param>
    /// <param name="key">The plugin's key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The stream.</returns>
    [HttpGet("live/{channelId}.ts")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult> GetLiveStream([FromRoute] string channelId, [FromQuery] string? key, CancellationToken cancellationToken)
    {
        var config = Config;
        var channel = BbcChannel.Find(channelId);
        if (!IsKeyValid(config, key) || channel is null)
        {
            return NotFound();
        }

        if (!_repackager.Available)
        {
            _logger.LogWarning("BBC TV: Jellyfin's ffmpeg wasn't found, so {Channel} can't be repackaged", channel.Name);
            return Redirect($"{Request.PathBase}/BbcLiveTv/stream/{channel.Id}.m3u8?key={key}");
        }

        return await RepackageAsync(channel, config.MaxBitrate, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ActionResult> RepackageAsync(BbcChannel channel, int maxBitrate, CancellationToken cancellationToken)
    {
        var opening = _firstOpen.Begin("/BbcLiveTv/playlist.m3u", [$"{Request.Scheme}://{Request.Host}{Request.PathBase}{Request.Path}{Request.QueryString}"], channel.Name);
        opening.Report = (message, name) => Activity.Add(ActivityKind.Stream, message, name);
        string url;
        try
        {
            url = await _bbc.GetStreamUrlAsync(channel, maxBitrate, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "BBC TV: couldn't open {Channel}", channel.Name);
            _stats.Record(channel.Id, ex.Message);
            Activity.Add(ActivityKind.Error, "Couldn't open the stream: " + ex.Message, channel.Name);
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }

        if (_stats.Record(channel.Id, null))
        {
            _logger.LogInformation("BBC TV: opening {Channel}", channel.Name);
            Activity.Add(ActivityKind.Stream, "Opened the stream", channel.Name);
        }

        Shared.Cpu.CpuUse.Opened(channel.Id, $"{Request.Scheme}://{Request.Host}{Request.PathBase}{Request.Path}{Request.QueryString}");
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "video/mp2t";
        Response.Headers.CacheControl = "no-store";
        await Response.StartAsync(cancellationToken).ConfigureAwait(false);
        var errors = await _repackager.RunAsync(url, Response.Body, channel.Id, channel.Name, live => _bbc.FollowCaptions(channel, url, live), () => _subtitles.Saw(channel.Id, SubtitleTrack.Ttml, "DASH", DateTime.UtcNow), opening, HttpContext.RequestAborted).ConfigureAwait(false);
        if (errors.Length > 0)
        {
            Activity.Add(ActivityKind.Warning, "The stream stopped: " + errors, channel.Name);
        }

        return new EmptyResult();
    }

    private static bool IsKeyValid(PluginConfiguration config, string? key)
        => !string.IsNullOrEmpty(config.ApiKey)
            && key is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(config.ApiKey));
}
