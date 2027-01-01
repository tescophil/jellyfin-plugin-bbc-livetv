using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.Shared.Streaming;
using Xunit;

namespace Jellyfin.Plugin.BbcLiveTv.Tests;

public class CaptionTests
{
    // The shape of the BBC's pieces, with made-up words
    internal const string Piece = """
        moof....mdat<?xml version='1.0' encoding='UTF-8'?><tt xmlns="http://www.w3.org/ns/ttml" xmlns:tts="http://www.w3.org/ns/ttml#styling" xml:space="default"><head><styling><style xml:id="defaultStyle" tts:color="#ffffff"/><style xml:id="style-3" tts:fontSize="150%"/><style xml:id="style-4" tts:color="#FFFF00" tts:backgroundColor="#000000"/><style xml:id="style-5" tts:color="#FFFFFF"/></styling></head><body style="defaultStyle"><div><!-- text --><p end="499500:40:01.040" style="style-3" xml:id="s1" begin="499500:40:00.000"><span style="style-4">Is that<br/>so?</span><br/><span style="style-5">It is.</span></p><p end="499500:40:03.840" style="style-3" xml:id="s2" begin="499500:40:01.040"><span style="style-5">Good &amp; well.</span></p><p xml:id="s3"/></div></body></tt>
        """;

    [Fact]
    public void ReadsWordsTimesAndSpeakersColours()
    {
        var captions = CaptionPiece.Parse(Encoding.UTF8.GetBytes(Piece))!;
        Assert.Equal([(1798202400.0, 1798202401.04, "Is that\nso?\nIt is."), (1798202401.04, 1798202403.84, "Good & well.")], captions.Select(c => (c.Start, c.End, c.Text)));
        Assert.Equal([("Is that\nso?", "#ffff00"), ("\nIt is.", null)], captions[0].Parts!);
        Assert.Null(captions[1].Parts);
        Assert.Null(CaptionPiece.Parse([1, 2, 3]));
        Assert.Null(CaptionPiece.Parse(Encoding.UTF8.GetBytes("<tt><oops></tt>")));
    }

    /// <summary>The numbers are from BBC One on 25 December 2026: piece 468281884 starts at 42791.761 s.</summary>
    [Fact]
    public void FindsTheMediaClock()
        => Assert.Equal(468281883 * 3.84, CaptionFollower.ToMediaClock(42791.761333 - 2.3, 1798202459), 2);

    [Theory]
    [InlineData(2.3, true)]
    [InlineData(5.1, true)]
    [InlineData(2.3, false)] // the picture's piece has no number: the usual lead is used
    public async Task PutsWordsOnThePicturesClock(double lead, bool numbered)
    {
        // Somebody turns subtitles on a minute into the stream. The engine writes the first piece at 1 s, and ffmpeg adds 0.4 s.
        var newest = Newest();
        var first = newest - 15;
        var web = new Web(n => n > newest + 2 ? null : Words(n, n - first));
        using var live = new LiveSubtitles("BBC");
        using var client = new HttpClient(web, false);
        var follower = Follower(client, live, 0.4);
        for (var n = first; n <= newest; n++)
        {
            follower.Sent(Segment(n, numbered), Raw(n, lead), (long)((1 + ((n - first) * 3.84)) * 90000));
        }

        var cues = await RunAsync(follower, live);
        Assert.Equal(newest + 2 - first, cues.Keys.Max());
        Assert.InRange(cues.Keys.Min(), 1, 8); // also what a player that runs behind still has to show
        Assert.All(cues, c => Assert.Equal(1.4 + (c.Key * 3.84) + 1, c.Value, 2));
    }

    /// <summary>After ffmpeg was restarted, and when pieces were left out: each word still goes with its own picture.</summary>
    [Fact]
    public async Task StaysInSync_AfterARestartAndAGap()
    {
        var newest = Newest();
        var web = new Web(n => n > newest ? null : Words(n, newest - n));
        using var live = new LiveSubtitles("BBC");
        using var client = new HttpClient(web, false);

        // The stream already ran for 500 s. Two pieces are missing after the second.
        var follower = Follower(client, live, 500);
        double Output(long n) => n <= newest - 5 ? (n - (newest - 6)) * 3.84 : (n - (newest - 4)) * 3.84;
        foreach (var n in new[] { newest - 6, newest - 5, newest - 2, newest - 1, newest })
        {
            follower.Sent(Segment(n, true), Raw(n, 2.3), (long)Math.Round(Output(n) * 90000));
        }

        var cues = await RunAsync(follower, live);
        Assert.DoesNotContain(cues.Keys, k => k > 6); // what was on before this ffmpeg started
        foreach (var n in new[] { newest - 6, newest - 5, newest - 2, newest - 1, newest })
        {
            Assert.Equal(500 + Output(n) + 1, cues[(int)(newest - n)], 2);
        }
    }

    [Fact]
    public async Task SaysWhenAChannelHasNone()
    {
        using var live = new LiveSubtitles("BBC");
        using var client = new HttpClient();
        var follower = new CaptionFollower(client, _ => Task.FromResult<IReadOnlyList<string>>([]), live, () => 0, "BBC One");
        follower.Sent(Segment(Newest(), true), 90000, 90000);
        live.Answer(0);
        await follower.RunAsync(CancellationToken.None);
        Assert.Contains("\"track\":false", live.Answer(0), StringComparison.Ordinal);
    }

    private static long Newest() => (long)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 3840.0) - 3;

    private static CaptionFollower Follower(HttpClient client, LiveSubtitles live, double added)
        => new(client, _ => Task.FromResult<IReadOnlyList<string>>(["https://cdn/t=3840/c/$Number$.m4s"]), live, () => added, "BBC One");

    private static HlsFeeder.Segment Segment(long number, bool numbered)
        => HlsFeeder.Parse($"#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXT-X-MEDIA-SEQUENCE:{number}\n#EXTINF:3.84,\n{(numbered ? number : "x")}.ts\n", new Uri("https://cdn/t=3840/v/main.m3u8")).Segments[0];

    private static long Raw(long number, double lead) => (long)Math.Round((((number - 1) * 3.84) + lead) * 90000) % (1L << 33);

    private static string Words(long number, long text)
        => $"""<tt><body><div><p begin="{Time(((number - 1) * 3.84) + 1)}" end="{Time(((number - 1) * 3.84) + 2)}">{text}</p></div></body></tt>""";

    private static async Task<Dictionary<int, double>> RunAsync(CaptionFollower follower, LiveSubtitles live)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1.8));
        live.Answer(0);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => follower.RunAsync(stop.Token));
        using var answer = JsonDocument.Parse(live.Answer(0));
        Assert.True(answer.RootElement.GetProperty("track").GetBoolean());
        return answer.RootElement.GetProperty("cues").EnumerateArray().ToDictionary(c => int.Parse(c.GetProperty("t").GetString()!, CultureInfo.InvariantCulture), c => c.GetProperty("s").GetDouble());
    }

    private static string Time(double seconds)
        => string.Create(CultureInfo.InvariantCulture, $"{(long)(seconds / 3600)}:{(long)(seconds / 60) % 60:00}:{seconds % 60:00.000}");

    private sealed class Web(Func<long, string?> piece) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var body = piece(long.Parse(url.Split('/', '.')[^2], CultureInfo.InvariantCulture)) is { } text ? Encoding.UTF8.GetBytes(text) : null;
            return Task.FromResult(new HttpResponseMessage(body is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = new ByteArrayContent(body ?? []), RequestMessage = request });
        }
    }
}
