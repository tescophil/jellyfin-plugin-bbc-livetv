using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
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
/// (N - 1) times its length. The picture's own timestamps are that clock plus a fixed amount, on MPEG-TS's 33 bits.
/// </remarks>
public sealed partial class CaptionFollower
{
    /// <summary>
    /// Where MPEG-TS timestamps start again, in seconds.
    /// </summary>
    public const double Wrap = (1L << 33) / 90000.0;

    /// <summary>
    /// What the BBC's timestamps were ahead of its media clock in December 2026, on every channel looked at. Only used when it can't be measured.
    /// </summary>
    internal const double UsualLead = 2.3;

    private readonly HttpClient _client;
    private readonly Func<CancellationToken, Task<IReadOnlyList<string>>> _find;
    private readonly string _playlist;
    private readonly LiveSubtitles _live;
    private readonly string _label;
    private IReadOnlyList<string> _addresses = [];
    private double _length;
    private double _inputStart = double.NaN;
    private double _firstSent = double.NaN;
    private double _sent;
    private int _address;

    /// <summary>
    /// Initializes a new instance of the <see cref="CaptionFollower"/> class.
    /// </summary>
    /// <param name="client">For the requests.</param>
    /// <param name="find">Finds the addresses of the captions' pieces, best first, with $Number$ for the number.</param>
    /// <param name="playlist">The picture's HLS playlist.</param>
    /// <param name="live">Where the subtitles go.</param>
    /// <param name="label">The channel's name, for the log.</param>
    public CaptionFollower(HttpClient client, Func<CancellationToken, Task<IReadOnlyList<string>>> find, string playlist, LiveSubtitles live, string label)
    {
        _client = client;
        _find = find;
        _playlist = playlist;
        _live = live;
        _label = label;
    }

    /// <summary>
    /// Gets how long a stream's pieces are, from its address ("/t=3840/").
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns>The length in seconds.</returns>
    public static double PieceLength(string address)
        => LengthRegex().Match(address) is { Success: true } m && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms > 0 ? ms / 1000.0 : 3.84;

    /// <summary>
    /// Notes the first timestamp of the BBC's stream, as ffmpeg read it.
    /// </summary>
    /// <param name="seconds">The timestamp.</param>
    public void Started(double seconds) => Volatile.Write(ref _inputStart, seconds);

    /// <summary>
    /// Notes how far the stream sent to Jellyfin has got.
    /// </summary>
    /// <param name="first">Its first picture's timestamp.</param>
    /// <param name="last">Its latest picture's timestamp.</param>
    public void Sent(double first, double last)
    {
        Volatile.Write(ref _firstSent, first);
        Volatile.Write(ref _sent, last);
        _live.SetEdge(last);
    }

    /// <summary>
    /// Follows the captions until cancelled.
    /// </summary>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        double? shift = null;
        var next = 0L;
        var told = false;
        string? problem = null;
        while (true)
        {
            await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
            var start = Volatile.Read(ref _inputStart);
            var first = Volatile.Read(ref _firstSent);
            if (!_live.Wanted || double.IsNaN(start) || double.IsNaN(first))
            {
                continue;
            }

            try
            {
                if (_addresses.Count == 0)
                {
                    _addresses = await _find(cancellationToken).ConfigureAwait(false);
                    _live.SetTrack(_addresses.Count > 0);
                    if (_addresses.Count == 0)
                    {
                        return;
                    }

                    _length = PieceLength(_addresses[0]);
                }

                // From the BBC's media clock to the stream Jellyfin gets
                shift ??= first - ToMediaClock(start - await LeadAsync(cancellationToken).ConfigureAwait(false), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);

                // From a little before what is being sent now, as players run behind, up to the newest there is
                var now = Volatile.Read(ref _sent) - shift.Value;
                next = Math.Max(next, (long)Math.Floor((now - 40) / _length) + 1);
                while (await GetAsync(next, cancellationToken).ConfigureAwait(false) is { } piece)
                {
                    next++;
                    foreach (var caption in CaptionPiece.Parse(piece) ?? [])
                    {
                        if (!told)
                        {
                            told = true;
                            Activity.Add(ActivityKind.Stream, string.Create(CultureInfo.InvariantCulture, $"Subtitles found (picture {start:0.000}s, sent from {first:0.000}s, moved by {shift.Value:0.000}s)"), _label);
                        }

                        _live.Add(caption.Start + shift.Value, caption.End + shift.Value, caption.Text, caption.Parts);
                    }
                }

                // Not there yet, unless it is behind the picture: then it never will be
                if (next * _length < now - 8)
                {
                    next++;
                }

                problem = null;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                if (ex.Message != problem)
                {
                    Activity.Add(ActivityKind.Warning, "Subtitles unreadable: " + ex.Message, _label);
                }

                problem = ex.Message;
                _address = (_address + 1) % Math.Max(1, _addresses.Count);
                await Task.Delay(3000, cancellationToken).ConfigureAwait(false);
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
    /// Measures how far the picture's timestamps are ahead of the media clock, from one of its pieces.
    /// </summary>
    private async Task<double> LeadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var playlist = await _client.GetStringAsync(new Uri(_playlist), cancellationToken).ConfigureAwait(false);
            var pieces = playlist.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').ToList();
            var numbered = pieces.Count > 1 ? NumberRegex().Match(pieces[^2]) : Match.Empty;
            if (!numbered.Success)
            {
                return UsualLead;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(_playlist), pieces[^2]));
            request.Headers.Range = new RangeHeaderValue(0, 188 * 512);
            using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var tracker = new TsPtsTracker();
            tracker.Feed(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            if (tracker.FirstSeconds is not { } timestamp)
            {
                return UsualLead;
            }

            var media = (long.Parse(numbered.Groups[1].Value, CultureInfo.InvariantCulture) - 1) * PieceLength(_playlist);
            var lead = (timestamp - media) % Wrap;
            lead += lead < -Wrap / 2 ? Wrap : lead > Wrap / 2 ? -Wrap : 0;

            // Anything big means the numbers don't mean what they did
            return Math.Abs(lead) < 60 ? lead : UsualLead;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return UsualLead;
        }
    }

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

    [GeneratedRegex(@"(\d+)\.ts(\?|$)")]
    private static partial Regex NumberRegex();
}
