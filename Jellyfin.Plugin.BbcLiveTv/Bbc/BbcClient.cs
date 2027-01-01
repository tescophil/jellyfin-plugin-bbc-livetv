using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Jellyfin.Plugin.Shared.Streaming;
using Jellyfin.Plugin.Shared.Subtitles;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// Talks to the BBC: resolves live stream URLs with the media selector and reads schedules from iPlayer.
/// The approach follows iPlayarr (https://github.com/Nikorag/iplayarr, GPL-3.0).
/// </summary>
public sealed partial class BbcClient
{
    /// <summary>
    /// The user agent sent to the BBC. The BBC's CDNs refuse some non-browser clients.
    /// </summary>
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private const string MediaSelector = "https://open.live.bbc.co.uk/mediaselector/6/select/version/2.0/mediaset/iptv-all/vpid";
    private const string IblBase = "https://ibl.api.bbc.co.uk/ibl/v1";
    private const string ImageRecipe = "640x360";

    private static readonly TimeSpan _streamTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _scheduleTtl = TimeSpan.FromHours(1);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<BbcClient> _logger;
    private readonly ConcurrentDictionary<string, (DateTime Expires, IReadOnlyList<string> Urls)> _streamCache = new();
    private readonly ConcurrentDictionary<string, long> _rates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTime Expires, IReadOnlyList<BbcProgramme> Programmes)> _scheduleCache = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="BbcClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">Instance of the <see cref="IHttpClientFactory"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{BbcClient}"/> interface.</param>
    public BbcClient(IHttpClientFactory httpClientFactory, ILogger<BbcClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Gets the channel's HLS master playlist URLs, best CDN first.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The playlist URLs.</returns>
    public async Task<IReadOnlyList<string>> ResolveStreamsAsync(BbcChannel channel, CancellationToken cancellationToken)
    {
        if (_streamCache.TryGetValue(channel.Id, out var cached) && cached.Expires > DateTime.UtcNow)
        {
            return cached.Urls;
        }

        using var client = CreateClient();
        using var response = await client.GetAsync(new Uri($"{MediaSelector}/{channel.Vpid}/format/json"), cancellationToken).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        using var document = ParseJson(json);
        var root = document?.RootElement;

        // The media selector answers with {"result": "..."} when it won't offer a stream, e.g. outside the UK
        if (root is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String)
        {
            var reason = result.GetString();
            throw new InvalidOperationException(string.Equals(reason, "geolocation", StringComparison.OrdinalIgnoreCase)
                ? $"{channel.Name} is only available in the UK. The BBC sees this Jellyfin server as outside the UK."
                : $"The BBC did not offer a stream for {channel.Name} ({reason}).");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The BBC media selector answered {(int)response.StatusCode} for {channel.Name}.");
        }

        var connections = new List<(int Priority, string Href)>();
        if (root is { ValueKind: JsonValueKind.Object } media && media.TryGetProperty("media", out var mediaList) && mediaList.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in mediaList.EnumerateArray())
            {
                if (!item.TryGetProperty("connection", out var connectionList) || connectionList.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var connection in connectionList.EnumerateArray())
                {
                    var transferFormat = GetString(connection, "transferFormat");
                    var protocol = GetString(connection, "protocol");
                    var href = GetString(connection, "href");
                    if (string.Equals(transferFormat, "hls", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(protocol, "https", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrEmpty(href))
                    {
                        _ = int.TryParse(GetString(connection, "priority"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority);
                        connections.Add((priority, href));
                    }
                }
            }
        }

        var urls = connections.OrderBy(c => c.Priority).Select(c => c.Href).Distinct().ToList();
        if (urls.Count == 0)
        {
            throw new InvalidOperationException($"No live stream is available for {channel.Name}.");
        }

        _streamCache[channel.Id] = (DateTime.UtcNow.Add(_streamTtl), urls);
        return urls;
    }

    /// <summary>
    /// Finds out whether a channel's live stream has subtitles. The BBC sends them as a DASH stream of their own, listed
    /// as "captions" next to the picture's streams; the HLS playlist, which the plugin plays, has none.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What was found, and notes for the log on what the BBC offers and what its streams hold.</returns>
    public async Task<(SubtitleScan Scan, IReadOnlyList<string> Notes)> ScanSubtitlesAsync(BbcChannel channel, CancellationToken cancellationToken)
    {
        using var client = CreateClient();
        var scan = new SubtitleScan();
        var notes = new List<string>();
        foreach (var master in await ResolveStreamsAsync(channel, cancellationToken).ConfigureAwait(false))
        {
            if (await TryGetTextAsync(client, master, cancellationToken).ConfigureAwait(false) is { } playlist)
            {
                scan.AddHlsMaster(playlist);
                var kinds = MediaTypeRegex().Matches(playlist).Select(m => m.Groups[1].Value).Distinct().ToList();
                notes.Add("HLS playlist has: " + (kinds.Count == 0 ? "no separate tracks" : string.Join(", ", kinds)));
                break;
            }
        }

        // "iptv-all" is the list the plugin plays from; browsers use "pc", which has the DASH streams
        var readDash = false;
        foreach (var set in new[] { "iptv-all", "pc" })
        {
            var url = $"{MediaSelector.Replace("/iptv-all/", $"/{set}/", StringComparison.Ordinal)}/{channel.Vpid}/format/json";
            var json = await TryGetTextAsync(client, url, cancellationToken).ConfigureAwait(false);
            notes.Add($"BBC offers for {set}: " + DescribeOffer(json));
            if (CaptionsType(json) is { } type)
            {
                var (words, note) = await LookForWordsAsync(client, DashManifests(json, true), cancellationToken).ConfigureAwait(false);
                notes.Add($"Captions ({set}, {type}): {note}");
                if (words is not null)
                {
                    scan.AddWords(SubtitleTrack.Ttml, "DASH", words);
                }
                else
                {
                    var ttml = type.Contains("tt", StringComparison.OrdinalIgnoreCase) && !type.Contains("vtt", StringComparison.OrdinalIgnoreCase);
                    scan.AddListed(ttml ? SubtitleTrack.Ttml : "Captions", "DASH", $"captions {type}".TrimEnd());
                }

                return (scan, notes);
            }

            foreach (var manifest in DashManifests(json).Take(3))
            {
                if (await TryGetTextAsync(client, manifest, cancellationToken).ConfigureAwait(false) is not { } text)
                {
                    continue;
                }

                readDash = true;
                scan.AddDash(text);
                notes.Add($"DASH manifest ({set}) has: " + DescribeDash(text));
                break;
            }
        }

        // Without a DASH manifest, finding nothing proves nothing: leave the channel as not checked
        return (readDash || scan.Tracks.Count > 0 ? scan : new SubtitleScan(), notes);
    }

    /// <summary>
    /// Gets the type of the captions a media selector answer offers, such as "application/ttml+xml".
    /// </summary>
    /// <param name="json">The answer.</param>
    /// <returns>The type, empty if it isn't given, or <c>null</c> if there are no captions.</returns>
    public static string? CaptionsType(string? json)
    {
        using var document = json is null ? null : ParseJson(json);
        return document?.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array
            ? media.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object && GetString(m, "kind") == "captions").Select(m => GetString(m, "type") ?? string.Empty).FirstOrDefault()
            : null;
    }

    /// <summary>
    /// Makes the followers of a channel's captions for one stream: a new one each time its ffmpeg is restarted.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>Makes a follower, given where the subtitles go and what ffmpeg adds to the timestamps.</returns>
    public Func<LiveSubtitles, Func<double?>, CaptionFollower> FollowCaptions(BbcChannel channel)
    {
        var client = CreateClient();
        IReadOnlyList<string>? found = null;
        return (live, added) =>
        {
            live.Language = "en";
            return new CaptionFollower(
                client,
                async cancellationToken => found ??= DashManifests(await client.GetStringAsync(new Uri($"{MediaSelector}/{channel.Vpid}/format/json"), cancellationToken).ConfigureAwait(false), true),
                live,
                added,
                channel.Name);
        };
    }

    /// <summary>
    /// Looks for words in a few pieces of a captions stream, from the last few minutes.
    /// </summary>
    private async Task<(string? Words, string Note)> LookForWordsAsync(HttpClient client, IReadOnlyList<string> addresses, CancellationToken cancellationToken)
    {
        var listed = addresses.Where(a => a.Contains("$Number$", StringComparison.Ordinal)).ToList();
        var result = ((string?)null, "no pieces listed");
        foreach (var address in listed)
        {
            // The same pieces come from several servers, and one of them may not answer
            var (words, note, read) = await LookForWordsAsync(client, address, cancellationToken).ConfigureAwait(false);
            result = (words, read ? note : $"{note} from {string.Join(", ", listed.Select(a => new Uri(a).Host).Distinct())}");
            if (read)
            {
                break;
            }
        }

        return result;
    }

    private async Task<(string? Words, string Note, bool Read)> LookForWordsAsync(HttpClient client, string address, CancellationToken cancellationToken)
    {
        var newest = (long)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 / CaptionFollower.PieceLength(address)) - 8;
        var read = 0;
        foreach (var back in new[] { 0, 5, 12, 25, 50, 90 })
        {
            var data = await TryGetBytesAsync(client, address.Replace("$Number$", (newest - back).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
            if (data is null || CaptionPiece.Parse(data) is not { } captions)
            {
                continue;
            }

            read++;
            if (captions.Count > 0)
            {
                return (captions[0].Text.Replace('\n', ' '), "words seen", true);
            }
        }

        return (null, read == 0 ? "no piece could be read" : "no words just then", read > 0);
    }

    /// <summary>
    /// Says what a media selector answer offers, such as "video dash x3, captions x1".
    /// </summary>
    /// <param name="json">The answer.</param>
    /// <returns>The description.</returns>
    public static string DescribeOffer(string? json)
    {
        using var document = json is null ? null : ParseJson(json);
        if (document?.RootElement is not { ValueKind: JsonValueKind.Object } root)
        {
            return "no answer";
        }

        if (!root.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Array)
        {
            return "nothing (" + (GetString(root, "result") ?? "no reason given") + ")";
        }

        var offers = media.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object).SelectMany(m =>
        {
            var kind = GetString(m, "kind") ?? "?";
            var formats = m.TryGetProperty("connection", out var c) && c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Select(x => GetString(x, "transferFormat") ?? GetString(x, "protocol") ?? "?")
                : [];
            return formats.Select(f => kind + " " + f);
        });
        var text = string.Join(", ", offers.GroupBy(o => o).Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Key} x{g.Count()}")));
        return text.Length == 0 ? "nothing" : text;
    }

    /// <summary>
    /// Says what tracks a DASH manifest has, such as "video/mp4 avc3, audio/mp4 mp4a, application/mp4 stpp".
    /// </summary>
    /// <param name="manifest">The manifest.</param>
    /// <returns>The description.</returns>
    public static string DescribeDash(string manifest)
    {
        try
        {
            return string.Join(", ", XDocument.Parse(manifest).Descendants().Where(e => e.Name.LocalName == "AdaptationSet").Select(set =>
            {
                string? Find(string name) => set.DescendantsAndSelf().Select(e => (string?)e.Attribute(name)).FirstOrDefault(v => !string.IsNullOrEmpty(v));
                return $"{Find("mimeType") ?? Find("contentType") ?? "?"} {Find("codecs")?.Split('.')[0]}".Trim();
            }).Distinct());
        }
        catch (XmlException)
        {
            return "something that isn't a manifest";
        }
    }

    /// <summary>
    /// Gets the DASH manifests in a media selector answer, best first.
    /// </summary>
    /// <param name="json">The answer.</param>
    /// <param name="captions">Whether to get those of the captions instead of the picture and sound.</param>
    /// <returns>Their addresses.</returns>
    public static IReadOnlyList<string> DashManifests(string? json, bool captions = false)
    {
        using var document = json is null ? null : ParseJson(json);
        if (document?.RootElement is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return media.EnumerateArray()
            .Where(m => m.ValueKind == JsonValueKind.Object && (GetString(m, "kind") == "captions") == captions && m.TryGetProperty("connection", out var c) && c.ValueKind == JsonValueKind.Array)
            .SelectMany(m => m.GetProperty("connection").EnumerateArray())
            .Where(c => string.Equals(GetString(c, "transferFormat"), "dash", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(GetString(c, "href")))
            .OrderBy(c => int.TryParse(GetString(c, "priority"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : int.MaxValue)
            .ThenByDescending(c => GetString(c, "href")!.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .Select(c => GetString(c, "href")!)
            .Distinct()
            .ToList();
    }

    private async Task<string?> TryGetTextAsync(HttpClient client, string url, CancellationToken cancellationToken)
        => await TryGetBytesAsync(client, url, cancellationToken).ConfigureAwait(false) is { } data ? Encoding.UTF8.GetString(data).TrimStart('\uFEFF') : null;

    private async Task<byte[]?> TryGetBytesAsync(HttpClient client, string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(new Uri(url), cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "BBC TV: {Url} failed", url);
            return null;
        }
    }

    /// <summary>
    /// Builds the HLS playlist that Jellyfin plays for a channel: a master playlist holding only the chosen
    /// variant (the best at or under <paramref name="maxBitrate"/>) from the first CDN that answers, with
    /// absolute URLs so that Jellyfin fetches the rest straight from the BBC.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="maxBitrate">The highest bitrate to use, or 0 for the best offered.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The playlist, or <c>null</c> if no CDN answered, and the best master playlist URL to fall back on.</returns>
    public async Task<(string? Playlist, string FallbackUrl)> GetStreamPlaylistAsync(BbcChannel channel, int maxBitrate, CancellationToken cancellationToken)
    {
        var masters = await ResolveStreamsAsync(channel, cancellationToken).ConfigureAwait(false);
        using var client = CreateClient();

        foreach (var master in masters)
        {
            try
            {
                using var response = await client.GetAsync(new Uri(master), cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogDebug("BBC TV: {Url} answered {Status}", master, response.StatusCode);
                    continue;
                }

                var playlist = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var masterUri = response.RequestMessage?.RequestUri ?? new Uri(master);
                return (BuildPlaylist(masterUri, playlist, maxBitrate), master);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "BBC TV: {Url} failed", master);
            }
        }

        // None answered here, so look the streams up afresh next time and let ffmpeg try the best one itself
        _streamCache.TryRemove(channel.Id, out _);
        return (null, masters[0]);
    }

    /// <summary>
    /// Gets the HLS playlist URL to repackage for a channel: the chosen variant (the best at or under
    /// <paramref name="maxBitrate"/>) from the first CDN that answers.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="maxBitrate">The highest bitrate to use, or 0 for the best offered.</param>
    /// <param name="avoid">A URL this gave before that stopped working: the other CDNs are tried first.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The URL of the chosen variant, or of a master playlist if no variant could be chosen.</returns>
    public async Task<string> GetStreamUrlAsync(BbcChannel channel, int maxBitrate, string? avoid, CancellationToken cancellationToken)
    {
        if (avoid is not null)
        {
            _streamCache.TryRemove(channel.Id, out _);
        }

        var masters = await ResolveStreamsAsync(channel, cancellationToken).ConfigureAwait(false);
        if (avoid is not null)
        {
            masters = [.. masters.OrderBy(m => string.Equals(new Uri(m).Host, new Uri(avoid).Host, StringComparison.OrdinalIgnoreCase) ? 1 : 0)];
        }

        using var client = CreateClient();

        foreach (var master in masters)
        {
            try
            {
                using var response = await client.GetAsync(new Uri(master), cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogDebug("BBC TV: {Url} answered {Status}", master, response.StatusCode);
                    continue;
                }

                var playlist = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var uri = response.RequestMessage?.RequestUri ?? new Uri(master);
                var chosen = PickVariant(uri, playlist, maxBitrate);
                _rates[channel.Id] = Shared.Streaming.HlsFeeder.RateOf(playlist, uri, chosen);
                return chosen;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "BBC TV: {Url} failed", master);
            }
        }

        _streamCache.TryRemove(channel.Id, out _);
        return masters[0];
    }

    /// <summary>What the BBC said the bit rate is of the stream <see cref="GetStreamUrlAsync"/> last chose for a channel.</summary>
    /// <param name="channel">The channel.</param>
    /// <returns>Bits per second, or null when it isn't known.</returns>
    public long? StatedRate(BbcChannel channel) => _rates.TryGetValue(channel.Id, out var rate) && rate > 0 ? rate : null;

    /// <summary>
    /// Turns the BBC's master playlist into the one Jellyfin plays: only the chosen variant if one can be chosen
    /// safely, otherwise the whole playlist. Either way every URL in it is made absolute.
    /// </summary>
    /// <param name="masterUri">The master playlist's URL, that its relative URLs resolve against.</param>
    /// <param name="playlist">The master playlist.</param>
    /// <param name="maxBitrate">The highest bitrate to use, or 0 for the best offered.</param>
    /// <returns>The playlist.</returns>
    public static string BuildPlaylist(Uri masterUri, string playlist, int maxBitrate)
    {
        var lines = playlist.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var chosen = PickVariant(masterUri, playlist, maxBitrate);
        if (!string.Equals(chosen, masterUri.ToString(), StringComparison.Ordinal))
        {
            for (var i = 0; i < lines.Count; i++)
            {
                if (!lines[i].StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal))
                {
                    continue;
                }

                var uri = lines.Skip(i + 1).FirstOrDefault(l => l.Trim().Length > 0 && !l.StartsWith('#'));
                if (uri is not null && string.Equals(new Uri(masterUri, uri.Trim()).ToString(), chosen, StringComparison.Ordinal))
                {
                    return $"#EXTM3U\n{lines[i]}\n{chosen}\n";
                }
            }
        }

        var absolute = lines.Select(line =>
        {
            if (line.StartsWith('#'))
            {
                return UriAttributeRegex().Replace(line, m => $"URI=\"{new Uri(masterUri, m.Groups[1].Value)}\"");
            }

            return line.Trim().Length == 0 ? line : new Uri(masterUri, line.Trim()).ToString();
        });
        return string.Join('\n', absolute) + "\n";
    }

    /// <summary>
    /// Picks a variant from an HLS master playlist.
    /// </summary>
    /// <param name="masterUri">The master playlist's URL, that its relative URLs resolve against.</param>
    /// <param name="playlist">The master playlist.</param>
    /// <param name="maxBitrate">The highest bitrate to use, or 0 for the best offered.</param>
    /// <returns>The URL of the chosen variant, or of the master playlist if it's not safe to choose one.</returns>
    public static string PickVariant(Uri masterUri, string playlist, int maxBitrate)
    {
        var lines = playlist.Split('\n').Select(l => l.Trim()).ToList();

        // With separate audio renditions a single variant would play without sound, so leave the choice to ffmpeg
        if (lines.Any(l => l.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal) && l.Contains("TYPE=AUDIO", StringComparison.Ordinal) && l.Contains("URI=", StringComparison.Ordinal)))
        {
            return masterUri.ToString();
        }

        var variants = new List<(long Bandwidth, bool HasVideo, string Uri)>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (!lines[i].StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal))
            {
                continue;
            }

            var attributes = lines[i];
            var uri = lines.Skip(i + 1).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'));
            if (uri is null)
            {
                continue;
            }

            var bandwidthMatch = BandwidthRegex().Match(attributes);
            var bandwidth = bandwidthMatch.Success ? long.Parse(bandwidthMatch.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            var hasVideo = attributes.Contains("RESOLUTION=", StringComparison.Ordinal);
            variants.Add((bandwidth, hasVideo, new Uri(masterUri, uri).ToString()));
        }

        var video = variants.Where(v => v.HasVideo).ToList();
        if (video.Count == 0)
        {
            return masterUri.ToString();
        }

        var allowed = maxBitrate > 0 ? video.Where(v => v.Bandwidth <= maxBitrate).ToList() : video;
        var chosen = allowed.Count > 0
            ? allowed.MaxBy(v => v.Bandwidth)
            : video.MinBy(v => v.Bandwidth);
        return chosen.Uri;
    }

    /// <summary>
    /// Gets the channel's schedule for the iPlayer days that cover the given range.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="startUtc">The start of the range.</param>
    /// <param name="endUtc">The end of the range.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="fresh">Whether to fetch every day again rather than use one read in the last hour.</param>
    /// <returns>The broadcasts, in order.</returns>
    public async Task<IReadOnlyList<BbcProgramme>> GetScheduleAsync(BbcChannel channel, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken, bool fresh = false)
    {
        // iPlayer's schedule days are UK calendar dates, but run from about 05:00 to 05:00, so start a day early
        var firstDay = UkDate(startUtc).AddDays(-1);
        var lastDay = UkDate(endUtc);
        if (lastDay > firstDay.AddDays(15))
        {
            lastDay = firstDay.AddDays(15);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var programmes = new List<BbcProgramme>();
        for (var day = firstDay; day <= lastDay; day = day.AddDays(1))
        {
            foreach (var programme in await GetScheduleDayAsync(channel, day, fresh, cancellationToken).ConfigureAwait(false))
            {
                if (programme.End > startUtc && programme.Start < endUtc && seen.Add(programme.Id))
                {
                    programmes.Add(programme);
                }
            }
        }

        return programmes.OrderBy(p => p.Start).ToList();
    }

    private async Task<IReadOnlyList<BbcProgramme>> GetScheduleDayAsync(BbcChannel channel, DateOnly day, bool fresh, CancellationToken cancellationToken)
    {
        var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var key = $"{channel.IblId}/{date}";
        if (!fresh && _scheduleCache.TryGetValue(key, out var cached) && cached.Expires > DateTime.UtcNow)
        {
            return cached.Programmes;
        }

        IReadOnlyList<BbcProgramme> programmes;
        try
        {
            using var client = CreateClient();
            using var response = await client.GetAsync(new Uri($"{IblBase}/channels/{channel.IblId}/schedule/{date}"), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                // Days past the end of the published schedule aren't an error
                _logger.LogDebug("BBC TV: no schedule for {Channel} on {Date} ({Status})", channel.Name, date, response.StatusCode);
                programmes = [];
            }
            else
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                programmes = ParseSchedule(json);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // A missing day shouldn't take the rest of the guide down
            _logger.LogWarning(ex, "BBC TV: couldn't read the schedule for {Channel} on {Date}", channel.Name, date);
            Activity.Add(ActivityKind.Warning, $"Couldn't read the schedule for {date}: {ex.Message}", channel.Name);
            return [];
        }

        _scheduleCache[key] = (DateTime.UtcNow.Add(_scheduleTtl), programmes);
        return programmes;
    }

    /// <summary>
    /// Reads the broadcasts from an iPlayer schedule response.
    /// </summary>
    /// <param name="json">The response.</param>
    /// <returns>The broadcasts.</returns>
    public static IReadOnlyList<BbcProgramme> ParseSchedule(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("schedule", out var schedule)
            || !schedule.TryGetProperty("elements", out var elements)
            || elements.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var programmes = new List<BbcProgramme>();
        foreach (var element in elements.EnumerateArray())
        {
            var id = GetString(element, "id");
            var start = GetDate(element, "scheduled_start");
            var end = GetDate(element, "scheduled_end");
            if (id is null || start is null || end is null || !element.TryGetProperty("episode", out var episode) || episode.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var title = GetString(episode, "title");
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            string? description = null;
            string? shortDescription = null;
            if (episode.TryGetProperty("synopses", out var synopses) && synopses.ValueKind == JsonValueKind.Object)
            {
                description = GetString(synopses, "medium") ?? GetString(synopses, "large") ?? GetString(synopses, "small");
                shortDescription = GetString(synopses, "small");
            }

            string? category = null;
            if (episode.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Object)
            {
                category = GetString(labels, "category");
            }

            string? image = null;
            if (episode.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Object)
            {
                var template = GetString(images, "standard") ?? GetString(images, "promotional");
                if (template is not null && template.Contains("{recipe}", StringComparison.Ordinal))
                {
                    image = template.Replace("{recipe}", ImageRecipe, StringComparison.Ordinal);
                }
            }

            programmes.Add(new BbcProgramme(
                id,
                start.Value,
                end.Value,
                title,
                GetString(episode, "subtitle"),
                description,
                shortDescription,
                category,
                image,
                GetString(episode, "tleo_id"),
                GetBool(element, "repeat"),
                GetBool(element, "live") || GetBool(episode, "live"),
                GetString(episode, "id")));
        }

        return programmes;
    }

    private static DateOnly UkDate(DateTime utc)
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
        }
        catch (TimeZoneNotFoundException)
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
        }

        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone));
    }

    private static JsonDocument? ParseJson(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool GetBool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static DateTime? GetDate(JsonElement element, string name)
        => DateTimeOffset.TryParse(GetString(element, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
            ? value.UtcDateTime
            : null;

    private HttpClient CreateClient()
    {
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    [GeneratedRegex("#EXT-X-MEDIA:[^\n]*TYPE=([A-Z-]+)")]
    private static partial Regex MediaTypeRegex();

    [GeneratedRegex("URI=\"([^\"]*)\"")]
    private static partial Regex UriAttributeRegex();

    [GeneratedRegex(@"[:,]BANDWIDTH=(\d+)")]
    private static partial Regex BandwidthRegex();
}
