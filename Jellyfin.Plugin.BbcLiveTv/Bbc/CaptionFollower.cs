using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Status;
using Jellyfin.Plugin.Shared.Streaming;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// Follows a channel's captions stream next to its picture, and puts each subtitle on the clock of the stream the plugin
/// sends, for the Now and Next plugin to show. It only fetches anything while someone has subtitles on.
/// </summary>
/// <remarks>
/// The BBC numbers the pieces of the picture, the sound and the captions alike, from the start of 1970: piece N starts at
/// (N - 1) times its length. So each piece of the picture that is sent on says where that moment is in the stream Jellyfin gets.
/// </remarks>
public sealed partial class CaptionFollower : ISubtitleFollower
{
    /// <summary>
    /// Where MPEG-TS timestamps start again, in seconds.
    /// </summary>
    public const double Wrap = (1L << 33) / 90000.0;

    /// <summary>
    /// What the BBC's timestamps were ahead of its media clock in December 2026, on every channel looked at. Only used when a piece has no number.
    /// </summary>
    internal const double UsualLead = 2.3;

    private const int KeepMarks = 40;

    private readonly HttpClient _client;
    private readonly Func<CancellationToken, Task<IReadOnlyList<string>>> _find;
    private readonly LiveSubtitles _live;
    private readonly Func<double?> _added;
    private readonly string _label;
    private readonly object _lock = new();
    private readonly List<(double Media, double Length, double Output)> _marks = [];
    private IReadOnlyList<string> _addresses = [];
    private double _length;
    private int _address;

    /// <summary>
    /// Initializes a new instance of the <see cref="CaptionFollower"/> class.
    /// </summary>
    /// <param name="client">For the requests.</param>
    /// <param name="find">Finds the addresses of the captions' pieces, best first, with $Number$ for the number.</param>
    /// <param name="live">Where the subtitles go.</param>
    /// <param name="added">What ffmpeg adds to the timestamps it is given, in seconds; null until its first picture is out.</param>
    /// <param name="label">The channel's name, for the log.</param>
    public CaptionFollower(HttpClient client, Func<CancellationToken, Task<IReadOnlyList<string>>> find, LiveSubtitles live, Func<double?> added, string label)
    {
        _client = client;
        _find = find;
        _live = live;
        _added = added;
        _label = label;
    }

    /// <summary>
    /// Gets how long a stream's pieces are, from its address ("/t=3840/").
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns>The length in seconds.</returns>
    public static double PieceLength(string address)
        => LengthRegex().Match(address) is { Success: true } m && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms > 0 ? ms / 1000.0 : 3.84;

    /// <inheritdoc />
    public void Follow(string? playlist, string? language = null)
    {
        // The BBC's HLS playlists have no subtitles; its DASH ones do.
    }

    /// <inheritdoc />
    public void Sent(HlsFeeder.Segment segment, long raw, long output)
    {
        ArgumentNullException.ThrowIfNull(segment);

        // A piece's number says where it is on the media clock. Without one, its timestamp does, near enough.
        var length = PieceLength(segment.Uri.OriginalString);
        var media = NumberRegex().Match(segment.Uri.AbsolutePath) is { Success: true } number
            ? (long.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture) - 1) * length
            : double.NaN;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        if (!(Math.Abs(media - now) < 86400))
        {
            media = ToMediaClock((raw / 90000.0) - UsualLead, now);
        }

        lock (_lock)
        {
            _marks.Add((media, segment.Duration > 0 ? segment.Duration : length, output / 90000.0));
            if (_marks.Count > KeepMarks)
            {
                _marks.RemoveAt(0);
            }
        }
    }

    /// <summary>
    /// Follows the captions until cancelled.
    /// </summary>
    /// <param name="ct">Stops it.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync(CancellationToken ct)
    {
        var next = 0L;
        var told = false;
        string? problem = null;
        while (true)
        {
            await Task.Delay(1000, ct).ConfigureAwait(false);
            List<(double Media, double Length, double Output)> marks;
            lock (_lock)
            {
                marks = [.. _marks];
            }

            if (!_live.Wanted || marks.Count == 0 || _added() is not { } added)
            {
                continue;
            }

            try
            {
                if (_addresses.Count == 0)
                {
                    _addresses = await _find(ct).ConfigureAwait(false);
                    _live.SetTrack(_addresses.Count > 0);
                    if (_addresses.Count == 0)
                    {
                        return;
                    }

                    _length = PieceLength(_addresses[0]);
                }

                // From a little before what is being sent now, as players run behind, up to the newest there is. What was on
                // before the first picture was sent has no place in this stream.
                var now = marks[^1].Media + marks[^1].Length;
                next = Math.Max(next, (long)Math.Floor((Math.Max(now - 40, marks[0].Media) + 0.01) / _length) + 1);
                while (await GetAsync(next, ct).ConfigureAwait(false) is { } piece)
                {
                    next++;
                    foreach (var caption in CaptionPiece.Parse(piece) ?? [])
                    {
                        // By the picture it goes with, as a piece that is left out moves the rest
                        var mark = marks.FindLast(m => m.Media <= caption.Start + 0.01);
                        if (mark.Length <= 0)
                        {
                            mark = marks[0];
                        }

                        var shift = mark.Output + added - mark.Media;
                        if (!told)
                        {
                            told = true;
                            Activity.Add(ActivityKind.Stream, string.Create(CultureInfo.InvariantCulture, $"Subtitles found (picture of {mark.Media:0.000}s sent at {mark.Output + added:0.000}s)"), _label);
                        }

                        _live.Add(caption.Start + shift, caption.End + shift, caption.Text, caption.Parts);
                    }
                }

                // Not there yet, unless it is behind the picture: then it never will be
                if (next * _length < now - 8)
                {
                    next++;
                }

                problem = null;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                if (ex.Message != problem)
                {
                    Activity.Add(ActivityKind.Warning, "Subtitles unreadable: " + ex.Message, _label);
                }

                problem = ex.Message;
                _address = (_address + 1) % Math.Max(1, _addresses.Count);
                await Task.Delay(3000, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Finds the time on the BBC's media clock that a timestamp stands for: the one nearest to now.
    /// </summary>
    /// <param name="timestamp">The timestamp in seconds, less its lead.</param>
    /// <param name="now">The time in seconds since 1970.</param>
    /// <returns>The time on the media clock.</returns>
    public static double ToMediaClock(double timestamp, double now) => timestamp + (Math.Round((now - timestamp) / Wrap) * Wrap);

    /// <summary>
    /// Gets a piece of the captions, or <c>null</c> if it isn't there.
    /// </summary>
    private async Task<byte[]?> GetAsync(long number, CancellationToken cancellationToken)
    {
        var address = _addresses[_address].Replace("$Number$", number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        using var response = await _client.GetAsync(new Uri(address), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    [GeneratedRegex(@"/t=(\d+)/")]
    private static partial Regex LengthRegex();

    [GeneratedRegex(@"(\d+)\.ts$")]
    private static partial Regex NumberRegex();
}
