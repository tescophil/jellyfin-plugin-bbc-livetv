using System;
using System.Globalization;
using System.Net.Http;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using Jellyfin.Plugin.BbcLiveTv.Status;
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
    private readonly StreamStats _stats;
    private readonly StreamSessions _sessions;
    private readonly ILogger<BbcLiveTvController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="BbcLiveTvController"/> class.
    /// </summary>
    /// <param name="bbc">The BBC client.</param>
    /// <param name="stats">The stream stats.</param>
    /// <param name="sessions">The stream sessions.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{BbcLiveTvController}"/> interface.</param>
    public BbcLiveTvController(BbcClient bbc, StreamStats stats, StreamSessions sessions, ILogger<BbcLiveTvController> logger)
    {
        _bbc = bbc;
        _stats = stats;
        _sessions = sessions;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <summary>
    /// Gets the M3U playlist of BBC channels.
    /// </summary>
    /// <param name="key">The plugin's key.</param>
    /// <returns>The playlist.</returns>
    [HttpGet("playlist.m3u")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult GetPlaylist([FromQuery] string? key)
    {
        var config = Config;
        if (!IsKeyValid(config, key))
        {
            return NotFound();
        }

        var baseUrl = $"{Request.Scheme}://{Request.Host}{Request.PathBase}/BbcLiveTv";
        return Content(Feeds.BuildM3u(config, baseUrl), "audio/x-mpegurl", Encoding.UTF8);
    }

    /// <summary>
    /// Gets the XMLTV guide for the BBC channels.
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

        var xml = await Feeds.BuildXmlTvAsync(config, _bbc, cancellationToken).ConfigureAwait(false);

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
    /// Gets a channel's HLS playlist, pointing at the BBC's own stream.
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

        try
        {
            var (playlist, fallbackUrl) = await _bbc.GetStreamPlaylistAsync(channel, config.MaxBitrate, cancellationToken).ConfigureAwait(false);
            if (_stats.Record(channel.Id, null))
            {
                _logger.LogInformation("BBC Live TV: opening {Channel}", channel.Name);
                Activity.Add(ActivityKind.Stream, playlist is null ? "Opened the stream (passed the BBC's playlist straight through)" : "Opened the stream", channel.Name);
            }

            if (playlist is null)
            {
                return Redirect(fallbackUrl);
            }

            if (config.StartBufferSeconds > 0)
            {
                var baseUrl = $"{Request.Scheme}://{Request.Host}{Request.PathBase}/BbcLiveTv/media";
                playlist = _sessions.Start(playlist, (token, index) => $"{baseUrl}/{token}/{index.ToString(CultureInfo.InvariantCulture)}.m3u8");
            }

            Response.Headers.CacheControl = "no-cache";
            return Content(playlist, "application/vnd.apple.mpegurl", Encoding.UTF8);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "BBC Live TV: couldn't open {Channel}", channel.Name);
            _stats.Record(channel.Id, ex.Message);
            Activity.Add(ActivityKind.Error, "Couldn't open the stream: " + ex.Message, channel.Name);
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    /// <summary>
    /// Gets a copy of one of the BBC's media playlists for a stream that <see cref="GetStream"/> opened. The first
    /// copy leaves off the newest segments, so the stream starts a little behind live with a buffer.
    /// </summary>
    /// <param name="token">The stream's session token.</param>
    /// <param name="index">The playlist's index in the stream playlist.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The playlist.</returns>
    [HttpGet("media/{token}/{index}.m3u8")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult> GetMediaPlaylist([FromRoute] string token, [FromRoute] int index, CancellationToken cancellationToken)
    {
        var url = _sessions.Lookup(token, index, out var first);
        if (url is null)
        {
            return NotFound();
        }

        try
        {
            var (playlist, uri) = await _bbc.GetMediaPlaylistAsync(url, cancellationToken).ConfigureAwait(false);
            Response.Headers.CacheControl = "no-cache";
            return Content(StreamSessions.BuildMediaPlaylist(uri, playlist, first ? Config.StartBufferSeconds : 0), "application/vnd.apple.mpegurl", Encoding.UTF8);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "BBC Live TV: couldn't fetch {Url}", url);
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    private static bool IsKeyValid(PluginConfiguration config, string? key)
        => !string.IsNullOrEmpty(config.ApiKey)
            && key is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(config.ApiKey));
}
