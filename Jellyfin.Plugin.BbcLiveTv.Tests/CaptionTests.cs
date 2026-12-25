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
    [InlineData(2.3, false)] // the picture's piece can't be read: the usual lead is used
    public async Task PutsWordsOnThePicturesClock(double lead, bool measurable)
    {
        // ffmpeg starts at a piece about 12 seconds old; its first picture goes out at 1.4 s
        var number = (long)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 3840.0) - 3;
        var media = (number - 1) * 3.84;
        var web = new Web(n => n > number + 2 ? null : $"""<tt><body><div><p begin="{Time((n - 1) * 3.84 + 1)}" end="{Time((n - 1) * 3.84 + 2)}">{n - number}</p></div></body></tt>""");
        if (measurable)
        {
            web.Pages["https://cdn/t=3840/main.m3u8"] = Encoding.UTF8.GetBytes($"#EXTM3U\n#EXTINF:3.84,\n{number}.ts\n#EXTINF:3.84,\n{number + 1}.ts\n");
            web.Pages[$"https://cdn/t=3840/{number}.ts"] = Picture(media + lead);
        }

        using var live = new LiveSubtitles("BBC");
        using var client = new HttpClient(web, false);
        var follower = new CaptionFollower(client, _ => Task.FromResult<IReadOnlyList<string>>(["https://cdn/t=3840/c/$Number$.m4s"]), "https://cdn/t=3840/main.m3u8", live, "BBC One");
        follower.Started((media + lead) % CaptionFollower.Wrap);
        follower.Sent(1.4, 9);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1.8));
        var run = follower.RunAsync(stop.Token);
        live.Answer(0);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        using var answer = JsonDocument.Parse(live.Answer(0));
        Assert.True(answer.RootElement.GetProperty("track").GetBoolean());
        var cues = answer.RootElement.GetProperty("cues").EnumerateArray().ToDictionary(c => int.Parse(c.GetProperty("t").GetString()!, CultureInfo.InvariantCulture), c => c.GetProperty("s").GetDouble());
        Assert.Equal(2, cues.Keys.Max());
        Assert.True(cues.Keys.Min() < 0, "also what a player that runs behind still has to show");
        Assert.All(cues, c => Assert.Equal(1.4 + (c.Key * 3.84) + 1, c.Value, 2));
    }

    [Fact]
    public async Task SaysWhenAChannelHasNone()
    {
        using var live = new LiveSubtitles("BBC");
        using var client = new HttpClient();
        var follower = new CaptionFollower(client, _ => Task.FromResult<IReadOnlyList<string>>([]), string.Empty, live, "BBC One");
        follower.Started(1);
        follower.Sent(1.4, 2);
        live.Answer(0);
        await follower.RunAsync(CancellationToken.None);
        Assert.Contains("\"track\":false", live.Answer(0), StringComparison.Ordinal);
    }

    private static string Time(double seconds)
        => string.Create(CultureInfo.InvariantCulture, $"{(long)(seconds / 3600)}:{(long)(seconds / 60) % 60:00}:{seconds % 60:00.000}");

    /// <summary>An MPEG-TS packet with the start of a picture in it.</summary>
    private static byte[] Picture(double seconds)
    {
        var pts = (long)Math.Round(seconds * 90000) % (1L << 33);
        var packet = new byte[188];
        byte[] head = [0x47, 0x41, 0x00, 0x10, 0, 0, 1, 0xE0, 0, 0, 0x80, 0x80, 5, (byte)(0x21 | ((pts >> 29) & 0x0E)), (byte)(pts >> 22), (byte)(((pts >> 14) & 0xFE) | 1), (byte)(pts >> 7), (byte)(((pts << 1) & 0xFE) | 1)];
        head.CopyTo(packet, 0);
        return packet;
    }

    private sealed class Web(Func<long, string?> piece) : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Pages { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var body = url.Contains("/c/", StringComparison.Ordinal)
                ? piece(long.Parse(url.Split('/', '.')[^2], CultureInfo.InvariantCulture)) is { } text ? Encoding.UTF8.GetBytes(text) : null
                : Pages.GetValueOrDefault(url);
            return Task.FromResult(new HttpResponseMessage(body is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = new ByteArrayContent(body ?? []), RequestMessage = request });
        }
    }
}
