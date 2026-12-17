using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// Gives each stream Jellyfin opens a head start, so that playback doesn't pause a few seconds after a channel starts.
/// </summary>
/// <remarks>
/// ffmpeg joins a live HLS stream only three segments (about 11 seconds) behind the live edge. It reads those at once,
/// then has to wait for the BBC to publish each new segment, so a player that starts on that small burst soon catches
/// up with it and stalls. So the stream playlists Jellyfin gets point at the plugin's own copies of the BBC's media
/// playlists. The first copy each stream fetches leaves off the newest segments, so ffmpeg joins further back; the
/// next fetch has them all, and ffmpeg reads the extra segments straight away, which gives the player a buffer.
/// </remarks>
public sealed partial class StreamSessions
{
    /// <summary>
    /// The fewest segments the first copy of a playlist keeps.
    /// </summary>
    private const int MinSegments = 4;

    private static readonly TimeSpan _idle = TimeSpan.FromHours(6);

    private readonly ConcurrentDictionary<string, Session> _sessions = new();

    /// <summary>
    /// Starts a session for a stream playlist: points every playlist it names at <paramref name="mediaUrl"/>.
    /// </summary>
    /// <param name="playlist">The stream playlist, with absolute URLs.</param>
    /// <param name="mediaUrl">Makes the URL the plugin serves a media playlist at, from the session token and the playlist's index.</param>
    /// <returns>The stream playlist to give Jellyfin.</returns>
    public string Start(string playlist, Func<string, int, string> mediaUrl)
    {
        Prune();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var urls = new List<string>();
        int Add(string url)
        {
            var index = urls.IndexOf(url);
            if (index < 0)
            {
                urls.Add(url);
                index = urls.Count - 1;
            }

            return index;
        }

        var lines = playlist.Split('\n').Select(line =>
        {
            if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
            {
                return UriAttributeRegex().Replace(line, m => $"URI=\"{mediaUrl(token, Add(m.Groups[1].Value))}\"");
            }

            return line.Trim().Length == 0 || line.StartsWith('#') ? line : mediaUrl(token, Add(line.Trim()));
        }).ToList();

        _sessions[token] = new Session(urls);
        return string.Join('\n', lines);
    }

    /// <summary>
    /// Gets the BBC media playlist URL that a session's playlist stands for.
    /// </summary>
    /// <param name="token">The session token.</param>
    /// <param name="index">The playlist's index.</param>
    /// <param name="first">Whether this is the first time the playlist is fetched in this session.</param>
    /// <returns>The URL, or <c>null</c> if the session isn't known.</returns>
    public string? Lookup(string token, int index, out bool first)
    {
        first = false;
        if (!_sessions.TryGetValue(token, out var session) || index < 0 || index >= session.Urls.Count)
        {
            return null;
        }

        session.LastUsed = DateTime.UtcNow;
        lock (session.Fetched)
        {
            first = session.Fetched.Add(index);
        }

        return session.Urls[index];
    }

    /// <summary>
    /// Makes a media playlist's URLs absolute and, on a session's first fetch, leaves off its newest segments.
    /// </summary>
    /// <param name="playlistUri">The media playlist's URL, that its relative URLs resolve against.</param>
    /// <param name="playlist">The media playlist.</param>
    /// <param name="holdBackSeconds">How many seconds of the newest segments to leave off, or 0 to keep them all.</param>
    /// <returns>The media playlist to give ffmpeg.</returns>
    public static string BuildMediaPlaylist(Uri playlistUri, string playlist, int holdBackSeconds)
    {
        var lines = playlist.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var absolute = lines.Select(line =>
        {
            if (line.StartsWith('#'))
            {
                return UriAttributeRegex().Replace(line, m => $"URI=\"{new Uri(playlistUri, m.Groups[1].Value)}\"");
            }

            return line.Trim().Length == 0 ? line : new Uri(playlistUri, line.Trim()).ToString();
        }).ToList();

        // A finished playlist isn't live, so ffmpeg plays it from the start anyway
        if (holdBackSeconds <= 0 || lines.Any(l => l.StartsWith("#EXT-X-ENDLIST", StringComparison.Ordinal)))
        {
            return string.Join('\n', absolute);
        }

        // Each segment is the #EXTINF line before its URL
        var segments = new List<(int UriLine, double Duration)>();
        double duration = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                var value = lines[i]["#EXTINF:".Length..].Split(',')[0];
                _ = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
            }
            else if (lines[i].Trim().Length > 0 && !lines[i].StartsWith('#'))
            {
                segments.Add((i, duration));
                duration = 0;
            }
        }

        var keep = segments.Count;
        double held = 0;
        while (keep > MinSegments && held < holdBackSeconds)
        {
            keep--;
            held += segments[keep].Duration > 0 ? segments[keep].Duration : 4;
        }

        if (keep == segments.Count)
        {
            return string.Join('\n', absolute);
        }

        return string.Join('\n', absolute.Take(segments[keep - 1].UriLine + 1)) + "\n";
    }

    private void Prune()
    {
        var cutoff = DateTime.UtcNow - _idle;
        foreach (var (token, session) in _sessions)
        {
            if (session.LastUsed < cutoff)
            {
                _sessions.TryRemove(token, out _);
            }
        }
    }

    [GeneratedRegex("URI=\"([^\"]*)\"")]
    private static partial Regex UriAttributeRegex();

    private sealed class Session(IReadOnlyList<string> urls)
    {
        public IReadOnlyList<string> Urls { get; } = urls;

        public HashSet<int> Fetched { get; } = [];

        public DateTime LastUsed { get; set; } = DateTime.UtcNow;
    }
}
